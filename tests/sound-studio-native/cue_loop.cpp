#include "../../BassAudioEngine/bass.h"
#include "../../BassAudioEngine/bassmix.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <limits>
#include <numbers>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>
#include <vector>

namespace
{
    constexpr DWORD kRateLow = 44100;
    constexpr DWORD kRateHigh = 48000;
    constexpr DWORD kProjectBufferMs = 1500;
    constexpr DWORD kProjectUpdateMs = 10;
    constexpr size_t kMaxEvents = 2048;
    static_assert(std::atomic<unsigned long long>::is_always_lock_free);
    static_assert(std::atomic<unsigned int>::is_always_lock_free);
    static_assert(std::atomic<bool>::is_always_lock_free);

    struct Event { LARGE_INTEGER qpc{}; QWORD sourceBytes{}; DWORD data{}; };
    struct Capture
    {
        std::vector<float> samples; // allocated before the DSP callback is installed
        std::atomic<unsigned long long> floatCount{0};
        std::atomic<unsigned long long> maxCallbackTicks{0};
        std::atomic<unsigned int> overflows{0};
    };
    struct SyncLog
    {
        std::array<Event, kMaxEvents> mixEvents{};
        std::array<Event, kMaxEvents> playEvents{};
        std::atomic<unsigned int> mixCount{0};
        std::atomic<unsigned int> playCount{0};
        std::atomic<unsigned long long> maxLoopTicks{0};
        std::atomic<unsigned int> loopFailures{0};
        QWORD loopStart{};
        std::atomic<bool> loopEnabled{false};
    };

    [[nodiscard]] unsigned long long Ticks() noexcept
    {
        LARGE_INTEGER value{};
        QueryPerformanceCounter(&value);
        return static_cast<unsigned long long>(value.QuadPart);
    }

    void UpdateMax(std::atomic<unsigned long long>& target, unsigned long long value) noexcept
    {
        auto previous = target.load(std::memory_order_relaxed);
        while (previous < value && !target.compare_exchange_weak(previous, value,
            std::memory_order_relaxed, std::memory_order_relaxed)) {}
    }

    void CALLBACK CaptureDsp(HDSP, DWORD, void* buffer, DWORD length, void* user)
    {
        auto& capture = *static_cast<Capture*>(user);
        const auto started = Ticks();
        const auto count = static_cast<unsigned long long>(length / sizeof(float));
        const auto offset = capture.floatCount.load(std::memory_order_relaxed);
        if (offset + count <= capture.samples.size())
        {
            std::memcpy(capture.samples.data() + offset, buffer, static_cast<size_t>(length));
            capture.floatCount.store(offset + count, std::memory_order_release);
        }
        else capture.overflows.fetch_add(1, std::memory_order_relaxed);
        UpdateMax(capture.maxCallbackTicks, Ticks() - started);
    }

    void LogEvent(std::array<Event, kMaxEvents>& events, std::atomic<unsigned int>& count, DWORD data) noexcept
    {
        const auto index = count.fetch_add(1, std::memory_order_relaxed);
        if (index >= events.size()) return;
        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        events[index] = Event{now, 0, data};
    }

    void CALLBACK MixTimeProbe(HSYNC, DWORD channel, DWORD data, void* user)
    {
        auto& log = *static_cast<SyncLog*>(user);
        LogEvent(log.mixEvents, log.mixCount, data);
        if (!log.loopEnabled.load(std::memory_order_relaxed)) return;
        const auto started = Ticks();
        if (!BASS_ChannelSetPosition(channel, log.loopStart, BASS_POS_BYTE))
            log.loopFailures.fetch_add(1, std::memory_order_relaxed);
        UpdateMax(log.maxLoopTicks, Ticks() - started);
    }

    void CALLBACK PlayTimeProbe(HSYNC, DWORD channel, DWORD data, void* user)
    {
        auto& log = *static_cast<SyncLog*>(user);
        LogEvent(log.playEvents, log.playCount, data);
    }

    void Write16(std::ofstream& file, uint16_t value) { file.write(reinterpret_cast<const char*>(&value), sizeof(value)); }
    void Write32(std::ofstream& file, uint32_t value) { file.write(reinterpret_cast<const char*>(&value), sizeof(value)); }

    std::filesystem::path MakeFixture(const std::filesystem::path& directory, DWORD rate, DWORD channels, int phase)
    {
        constexpr DWORD seconds = 12;
        const DWORD frames = rate * seconds;
        const uint32_t dataBytes = frames * channels * sizeof(int16_t);
        const auto path = directory / (std::to_string(rate) + "-" + std::to_string(channels) + "-" + std::to_string(phase) + ".wav");
        std::ofstream file(path, std::ios::binary);
        if (!file) throw std::runtime_error("cannot create fixture WAV");
        file.write("RIFF", 4); Write32(file, 36 + dataBytes); file.write("WAVEfmt ", 8);
        Write32(file, 16); Write16(file, 1); Write16(file, static_cast<uint16_t>(channels));
        Write32(file, rate); Write32(file, rate * channels * sizeof(int16_t));
        Write16(file, static_cast<uint16_t>(channels * sizeof(int16_t))); Write16(file, 16);
        file.write("data", 4); Write32(file, dataBytes);
        const DWORD pulseStep = rate / 10;
        for (DWORD frame = 0; frame < frames; ++frame)
        {
            int16_t sample = 0;
            if (frame % pulseStep < 4)
            {
                const DWORD marker = (frame / pulseStep + phase) % 16;
                const double amplitude = 0.52 + marker * 0.028;
                sample = static_cast<int16_t>(amplitude * 30000.0);
            }
            for (DWORD channel = 0; channel < channels; ++channel)
                Write16(file, static_cast<uint16_t>(sample));
        }
        if (!file) throw std::runtime_error("fixture WAV write failed");
        return path;
    }

    std::filesystem::path MakeToneFixture(const std::filesystem::path& directory, DWORD rate, DWORD channels)
    {
        constexpr DWORD seconds = 12;
        constexpr double toneHz = 437.0;
        const DWORD frames = rate * seconds;
        const uint32_t dataBytes = frames * channels * sizeof(int16_t);
        const auto path = directory / (std::to_string(rate) + "-" + std::to_string(channels) + "-tone.wav");
        std::ofstream file(path, std::ios::binary);
        if (!file) throw std::runtime_error("cannot create tone WAV");
        file.write("RIFF", 4); Write32(file, 36 + dataBytes); file.write("WAVEfmt ", 8);
        Write32(file, 16); Write16(file, 1); Write16(file, static_cast<uint16_t>(channels));
        Write32(file, rate); Write32(file, rate * channels * sizeof(int16_t));
        Write16(file, static_cast<uint16_t>(channels * sizeof(int16_t))); Write16(file, 16);
        file.write("data", 4); Write32(file, dataBytes);
        for (DWORD frame = 0; frame < frames; ++frame)
        {
            const double time = static_cast<double>(frame) / rate;
            const auto sample = static_cast<int16_t>(std::sin(2.0 * std::numbers::pi * toneHz * time) * 16000.0);
            for (DWORD channel = 0; channel < channels; ++channel)
                Write16(file, static_cast<uint16_t>(sample));
        }
        if (!file) throw std::runtime_error("tone WAV write failed");
        return path;
    }

    struct Chain
    {
        HSTREAM source{};
        HSTREAM mixer{};
        HDSP dsp{};
        HSYNC mixSync{};
        HSYNC playSync{};
        Capture capture;
        SyncLog log;
        DWORD rate{};
        DWORD channels{};
        double qpcFrequency{};

        Chain(const std::filesystem::path& path, DWORD sampleRate, DWORD channelCount, size_t captureSeconds = 10)
            : rate(sampleRate), channels(channelCount)
        {
            LARGE_INTEGER qpc{};
            QueryPerformanceFrequency(&qpc);
            qpcFrequency = static_cast<double>(qpc.QuadPart);
            capture.samples.resize(static_cast<size_t>(sampleRate) * channelCount * captureSeconds);
            source = BASS_StreamCreateFile(FALSE, path.c_str(), 0, 0,
                BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_STREAM_PRESCAN | BASS_UNICODE);
            if (!source) Fail("BASS_StreamCreateFile");
            mixer = BASS_Mixer_StreamCreate(sampleRate, channelCount, BASS_SAMPLE_FLOAT | BASS_MIXER_POSEX);
            if (!mixer) Fail("BASS_Mixer_StreamCreate");
            if (!BASS_Mixer_StreamAddChannel(mixer, source, BASS_MIXER_CHAN_NORAMPIN | BASS_MIXER_CHAN_BUFFER))
                Fail("BASS_Mixer_StreamAddChannel");
            dsp = BASS_ChannelSetDSP(mixer, CaptureDsp, &capture, 0);
            if (!dsp) Fail("BASS_ChannelSetDSP");
        }

        [[noreturn]] void Fail(const char* operation) const
        {
            throw std::runtime_error(std::string(operation) + " failed, BASS=" + std::to_string(BASS_ErrorGetCode()));
        }
        QWORD At(double seconds) const
        {
            const auto frame = static_cast<QWORD>(std::llround(seconds * rate));
            const QWORD frameBytes = static_cast<QWORD>(channels) * sizeof(float);
            const QWORD bytes = BASS_ChannelSeconds2Bytes(source, static_cast<double>(frame) / rate);
            return ((bytes + frameBytes / 2) / frameBytes) * frameBytes;
        }
        double TicksToMs(unsigned long long ticks) const { return ticks * 1000.0 / qpcFrequency; }
        void Start() { if (!BASS_ChannelPlay(mixer, FALSE)) Fail("BASS_ChannelPlay"); }
        void Stop() { if (mixer && !BASS_ChannelStop(mixer)) Fail("BASS_ChannelStop"); }

        void PrintPosition(const char* label) const
        {
            const auto raw = BASS_ChannelGetPosition(source, BASS_POS_BYTE);
            const auto heard = BASS_Mixer_ChannelGetPosition(source, BASS_POS_BYTE);
            const auto rendered = BASS_ChannelGetPosition(mixer, BASS_POS_BYTE);
            const double rawSec = BASS_ChannelBytes2Seconds(source, raw);
            const double heardSec = BASS_ChannelBytes2Seconds(source, heard);
            const double renderedSec = BASS_ChannelBytes2Seconds(mixer, rendered);
            std::cout << "  " << label << " source-rendered=" << std::fixed << std::setprecision(4) << rawSec
                << "s mixer-heard-estimate=" << heardSec << "s mixer-rendered=" << renderedSec
                << "s buffer-offset=" << (rawSec - heardSec) * rate << " samples / "
                << (rawSec - heardSec) * 1000.0 << " ms\n";
        }

        void DetachAndFree()
        {
            if (mixSync) { BASS_ChannelRemoveSync(source, mixSync); mixSync = 0; }
            if (playSync) { BASS_Mixer_ChannelRemoveSync(source, playSync); playSync = 0; }
            if (dsp) { BASS_ChannelRemoveDSP(mixer, dsp); dsp = 0; }
            if (mixer && source) BASS_Mixer_ChannelRemove(source);
            if (source) { BASS_StreamFree(source); source = 0; }
            if (mixer) { BASS_StreamFree(mixer); mixer = 0; }
        }
        ~Chain() { DetachAndFree(); }
    };

    void PrintCapturedPulses(const Chain& chain, const char* label)
    {
        const auto floats = chain.capture.floatCount.load(std::memory_order_acquire);
        const auto frames = floats / chain.channels;
        const auto limit = static_cast<size_t>((std::min)(frames, static_cast<unsigned long long>(chain.capture.samples.size() / chain.channels)));
        std::array<unsigned long long, 64> positions{};
        std::array<unsigned int, 64> markerIds{};
        size_t count = 0;
        bool inPulse = false;
        for (size_t frame = 0; frame < limit; ++frame)
        {
            float peak = 0;
            for (DWORD channel = 0; channel < chain.channels; ++channel)
                peak = (std::max)(peak, std::abs(chain.capture.samples[frame * chain.channels + channel]));
            const bool pulse = peak > 0.4F;
            if (pulse && !inPulse && count < positions.size())
            {
                positions[count] = frame;
                const float inputAmplitude = peak * (32768.0F / 30000.0F);
                markerIds[count] = static_cast<unsigned int>(std::clamp(std::lround((inputAmplitude - 0.52F) / 0.028F), 0L, 15L));
                ++count;
            }
            inPulse = pulse;
        }
        std::cout << "  " << label << " renderedFrames=" << frames << " pulseCount=" << count << " pulseFrames=";
        for (size_t index = 0; index < count; ++index) std::cout << (index ? "," : "") << positions[index];
        std::cout << " markerIds=";
        for (size_t index = 0; index < count; ++index) std::cout << (index ? "," : "") << markerIds[index];
        if (chain.capture.overflows.load()) std::cout << " CAPTURE_OVERFLOW=" << chain.capture.overflows.load();
        std::cout << '\n';
    }

    std::pair<long long, int> FirstPulseAfter(const Chain& chain, size_t startFrame)
    {
        const auto frames = static_cast<size_t>(chain.capture.floatCount.load(std::memory_order_acquire) / chain.channels);
        for (size_t frame = startFrame; frame < frames; ++frame)
        {
            float peak = 0;
            for (DWORD channel = 0; channel < chain.channels; ++channel)
                peak = (std::max)(peak, std::abs(chain.capture.samples[frame * chain.channels + channel]));
            if (peak <= 0.4F || (frame > startFrame && std::abs(chain.capture.samples[(frame - 1) * chain.channels]) > 0.4F))
                continue;
            const float inputAmplitude = peak * (32768.0F / 30000.0F);
            const int marker = static_cast<int>(std::clamp(std::lround((inputAmplitude - 0.52F) / 0.028F), 0L, 15L));
            return {static_cast<long long>(frame), marker};
        }
        return {-1, -1};
    }

    void TestSeek(const std::filesystem::path& path, DWORD rate, DWORD channels, bool mixerAware)
    {
        Chain chain(path, rate, channels, 5);
        chain.Start();
        std::this_thread::sleep_for(std::chrono::milliseconds(350));
        constexpr double targetSeconds = 4.05;
        const QWORD requested = chain.At(targetSeconds);
        const auto captureFrameAtRequest = static_cast<size_t>(chain.capture.floatCount.load(std::memory_order_acquire) / channels);
        const auto before = Ticks();
        const BOOL ok = mixerAware
            ? BASS_Mixer_ChannelSetPosition(chain.source, requested, BASS_POS_BYTE | BASS_POS_MIXER_RESET)
            : BASS_ChannelSetPosition(chain.source, requested, BASS_POS_BYTE);
        const auto after = Ticks();
        const auto captureFrameAfterCall = static_cast<size_t>(chain.capture.floatCount.load(std::memory_order_acquire) / channels);
        if (!ok) chain.Fail(mixerAware ? "BASS_Mixer_ChannelSetPosition" : "BASS_ChannelSetPosition");
        const QWORD actualRaw = BASS_ChannelGetPosition(chain.source, BASS_POS_BYTE);
        const QWORD actualHeard = BASS_Mixer_ChannelGetPosition(chain.source, BASS_POS_BYTE);
        const auto expectedSamples = static_cast<long long>(targetSeconds * rate);
        const auto actualSamples = static_cast<long long>(BASS_ChannelBytes2Seconds(chain.source, actualRaw) * rate + 0.5);
        const auto heardSamples = static_cast<long long>(BASS_ChannelBytes2Seconds(chain.source, actualHeard) * rate + 0.5);
        std::cout << "seek rate=" << rate << " channels=" << channels << " path="
            << (mixerAware ? "mixer-reset" : "source-direct") << " requested=" << expectedSamples
            << " actual-source=" << actualSamples << " error=" << actualSamples - expectedSamples
            << " samples; heard-position-estimate=" << heardSamples
            << " seek-call=" << chain.TicksToMs(after - before) << " ms capture-frame-before/after="
            << captureFrameAtRequest << '/' << captureFrameAfterCall << "\n";
        chain.PrintPosition("immediate");
        std::this_thread::sleep_for(std::chrono::milliseconds(1800));
        chain.PrintPosition("after playback");
        chain.Stop();
        PrintCapturedPulses(chain, "seek-output-PCM (mixer DSP capture)");
        const auto nextMarker = FirstPulseAfter(chain, captureFrameAtRequest);
        std::cout << "  first-captured-marker-at-or-after-request frame=" << nextMarker.first
            << " markerId=" << nextMarker.second << '\n';
        std::cout << "  DSP max callback=" << chain.TicksToMs(chain.capture.maxCallbackTicks.load())
            << " ms overflows=" << chain.capture.overflows.load() << '\n';
    }

    void TestLoop(const std::filesystem::path& path, DWORD rate, DWORD channels, double loopSeconds)
    {
        Chain chain(path, rate, channels, 8);
        constexpr double startSeconds = 2.0;
        const double endSeconds = startSeconds + loopSeconds;
        chain.log.loopStart = chain.At(startSeconds);
        chain.log.loopEnabled.store(true, std::memory_order_relaxed);
        const auto loopEnd = chain.At(endSeconds);
        chain.mixSync = BASS_ChannelSetSync(chain.source, BASS_SYNC_POS | BASS_SYNC_MIXTIME,
            loopEnd, MixTimeProbe, &chain.log);
        if (!chain.mixSync) chain.Fail("BASS_ChannelSetSync mix-time loop");
        chain.playSync = BASS_Mixer_ChannelSetSync(chain.source, BASS_SYNC_POS,
            loopEnd, PlayTimeProbe, &chain.log);
        if (!chain.playSync) chain.Fail("BASS_Mixer_ChannelSetSync play-time probe");
        chain.Start();
        std::this_thread::sleep_for(std::chrono::milliseconds(2400));
        chain.PrintPosition("loop-running");
        chain.Stop();
        chain.log.loopEnabled.store(false, std::memory_order_relaxed);
        const auto maxTicks = chain.log.maxLoopTicks.load();
        double syncDelayMs = -1.0;
        if (chain.log.mixCount.load() && chain.log.playCount.load())
        {
            const auto mixQpc = chain.log.mixEvents[0].qpc.QuadPart;
            const auto playQpc = chain.log.playEvents[0].qpc.QuadPart;
            syncDelayMs = (playQpc - mixQpc) * 1000.0 / chain.qpcFrequency;
        }
        std::cout << "loop rate=" << rate << " channels=" << channels << " span=" << loopSeconds
            << " s start=" << std::llround(startSeconds * rate) << " end="
            << std::llround(endSeconds * rate) << " samples; mix-time-callbacks="
            << chain.log.mixCount.load() << " play-time-callbacks=" << chain.log.playCount.load()
            << " loop-seek-failures=" << chain.log.loopFailures.load() << " callback-seek-max="
            << chain.TicksToMs(maxTicks) << " ms first-mix-to-play-sync=" << syncDelayMs
            << " ms; CPU-BASS=" << BASS_GetCPU() << "%\n";
        PrintCapturedPulses(chain, "loop-output-PCM (mixer DSP capture)");
        chain.DetachAndFree();
        const auto callbacksAtFree = chain.log.mixCount.load() + chain.log.playCount.load();
        std::this_thread::sleep_for(std::chrono::milliseconds(250));
        const auto callbacksAfterGrace = chain.log.mixCount.load() + chain.log.playCount.load();
        std::cout << "  post-free callback delta=" << callbacksAfterGrace - callbacksAtFree
            << " invalid-source-get=" << BASS_ChannelGetPosition(0x7ffffffeu, BASS_POS_BYTE) << '\n';
    }

    void TestToneLoopBoundary(const std::filesystem::path& path, DWORD rate, DWORD channels, double loopSeconds)
    {
        Chain chain(path, rate, channels, 8);
        constexpr double startSeconds = 2.03;
        const double endSeconds = startSeconds + loopSeconds;
        chain.log.loopStart = chain.At(startSeconds);
        chain.log.loopEnabled.store(true, std::memory_order_relaxed);
        chain.mixSync = BASS_ChannelSetSync(chain.source, BASS_SYNC_POS | BASS_SYNC_MIXTIME,
            chain.At(endSeconds), MixTimeProbe, &chain.log);
        if (!chain.mixSync) chain.Fail("tone boundary loop sync");
        chain.Start();
        std::this_thread::sleep_for(std::chrono::milliseconds(2400));
        chain.Stop();
        chain.log.loopEnabled.store(false, std::memory_order_relaxed);
        const auto floats = chain.capture.floatCount.load(std::memory_order_acquire);
        const auto frames = static_cast<size_t>(floats / channels);
        const auto firstBoundary = static_cast<size_t>(std::llround(endSeconds * rate));
        const auto loopFrames = static_cast<size_t>(std::llround(loopSeconds * rate));
        double maximumBoundaryJump = 0;
        double averageBoundaryJump = 0;
        size_t boundaries = 0;
        std::array<size_t, 64> boundaryFrames{};
        for (size_t index = 0; boundaries < boundaryFrames.size(); ++index)
        {
            const auto boundary = firstBoundary + index * loopFrames;
            if (boundary == 0 || boundary >= frames) break;
            const double jump = std::abs(chain.capture.samples[boundary * channels] -
                chain.capture.samples[(boundary - 1) * channels]);
            boundaryFrames[boundaries++] = boundary;
            maximumBoundaryJump = (std::max)(maximumBoundaryJump, jump);
            averageBoundaryJump += jump;
        }
        if (boundaries) averageBoundaryJump /= boundaries;
        double maximumOrdinaryStep = 0;
        for (size_t frame = 1; frame < frames; ++frame)
        {
            bool atBoundary = false;
            for (size_t index = 0; index < boundaries; ++index)
                if (frame >= boundaryFrames[index] - 2 && frame <= boundaryFrames[index] + 2)
                { atBoundary = true; break; }
            if (atBoundary) continue;
            const double step = std::abs(chain.capture.samples[frame * channels] -
                chain.capture.samples[(frame - 1) * channels]);
            maximumOrdinaryStep = (std::max)(maximumOrdinaryStep, step);
        }
        std::cout << "tone-loop rate=" << rate << " channels=" << channels << " span=" << loopSeconds
            << " s boundaries=" << boundaries << " loop-boundary-jump max=" << maximumBoundaryJump
            << " mean=" << averageBoundaryJump << " ordinary-tone-step-max=" << maximumOrdinaryStep
            << " frame; mix-time-callbacks=" << chain.log.mixCount.load() << '\n';
    }

    void TestLifecycle(const std::filesystem::path& path, const std::filesystem::path& switchPath, DWORD rate, DWORD channels)
    {
        unsigned int lateCallbacks = 0;
        unsigned int missingSwitchCallbacks = 0;
        for (int iteration = 0; iteration < 20; ++iteration)
        {
            Chain chain(path, rate, channels, 1);
            chain.mixSync = BASS_ChannelSetSync(chain.source, BASS_SYNC_POS | BASS_SYNC_MIXTIME,
                chain.At(0.05), MixTimeProbe, &chain.log);
            if (!chain.mixSync) chain.Fail("lifecycle mix sync");
            chain.Start();
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            BASS_ChannelPause(chain.mixer);
            BASS_ChannelPlay(chain.mixer, FALSE);
            for (int seek = 0; seek < 5; ++seek)
            {
                const auto target = chain.At(0.25 + seek * 0.1);
                if (!BASS_Mixer_ChannelSetPosition(chain.source, target, BASS_POS_BYTE | BASS_POS_MIXER_RESET))
                    chain.Fail("lifecycle repeated mixer seek");
            }
            chain.Stop();
            const auto before = chain.log.mixCount.load();
            chain.DetachAndFree();
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            lateCallbacks += chain.log.mixCount.load() - before;

            Chain replacement(switchPath, rate, channels, 1);
            replacement.mixSync = BASS_ChannelSetSync(replacement.source, BASS_SYNC_POS | BASS_SYNC_MIXTIME,
                replacement.At(0.05), MixTimeProbe, &replacement.log);
            if (!replacement.mixSync) replacement.Fail("replacement-track mix sync");
            replacement.Start();
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            if (replacement.log.mixCount.load() == 0) ++missingSwitchCallbacks;
            replacement.Stop();
            const auto replacementBeforeFree = replacement.log.mixCount.load();
            replacement.DetachAndFree();
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
            lateCallbacks += replacement.log.mixCount.load() - replacementBeforeFree;
        }
        std::cout << "lifecycle rate=" << rate << " channels=" << channels
            << " cycles=20 repeated-seek/pause/resume/stop/track-switch/remove/free late-callbacks=" << lateCallbacks
            << " missing-replacement-callbacks=" << missingSwitchCallbacks << '\n';
    }

    void TestBufferEffect(const std::filesystem::path& path, DWORD rate, DWORD channels, DWORD bufferMs)
    {
        if (!BASS_SetConfig(BASS_CONFIG_BUFFER, bufferMs))
            throw std::runtime_error("BASS_CONFIG_BUFFER change failed");
        Chain chain(path, rate, channels, 5);
        constexpr double probeSeconds = 1.0;
        const auto probePosition = chain.At(probeSeconds);
        chain.mixSync = BASS_ChannelSetSync(chain.source, BASS_SYNC_POS | BASS_SYNC_MIXTIME,
            probePosition, MixTimeProbe, &chain.log);
        if (!chain.mixSync) chain.Fail("buffer mix-time sync");
        chain.playSync = BASS_Mixer_ChannelSetSync(chain.source, BASS_SYNC_POS,
            probePosition, PlayTimeProbe, &chain.log);
        if (!chain.playSync) chain.Fail("buffer play-time sync");
        chain.Start();
        for (int attempt = 0; attempt < 500 && chain.log.playCount.load(std::memory_order_relaxed) == 0; ++attempt)
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
        chain.PrintPosition("buffer-probe");
        const auto mixCount = chain.log.mixCount.load();
        const auto playCount = chain.log.playCount.load();
        double callbackDelayMs = -1.0;
        if (mixCount && playCount)
            callbackDelayMs = (chain.log.playEvents[0].qpc.QuadPart - chain.log.mixEvents[0].qpc.QuadPart) *
                1000.0 / chain.qpcFrequency;
        chain.Stop();
        PrintCapturedPulses(chain, "buffer-output-PCM (mixer DSP capture)");
        std::cout << "buffer-profile rate=" << rate << " channels=" << channels << " configMs=" << bufferMs
            << " mixSyncs=" << mixCount << " playSyncs=" << playCount
            << " first-mix-to-play-sync=" << callbackDelayMs << " ms CPU-BASS=" << BASS_GetCPU() << "%\n";
    }

    void RunFormat(const std::filesystem::path& directory, DWORD rate, DWORD channels)
    {
        const auto path = MakeFixture(directory, rate, channels, 0);
        const auto replacementPath = MakeFixture(directory, rate, channels, 8);
        const auto tonePath = MakeToneFixture(directory, rate, channels);
        BASS_INFO device{};
        if (!BASS_GetInfo(&device)) throw std::runtime_error("BASS_GetInfo failed");
        std::cout << "\nformat rate=" << rate << " channels=" << channels << " BASS=" << std::hex
            << BASS_GetVersion() << " BASSmix=" << BASS_Mixer_GetVersion() << std::dec
            << " device=0(no-sound) BASS_CONFIG_BUFFER=" << BASS_GetConfig(BASS_CONFIG_BUFFER)
            << " updateMs=" << BASS_GetConfig(BASS_CONFIG_UPDATEPERIOD)
            << " deviceBuffer=" << BASS_GetConfig(BASS_CONFIG_DEV_BUFFER)
            << " infoLatency=" << device.latency << "s\n";
        TestBufferEffect(path, rate, channels, 250);
        TestBufferEffect(path, rate, channels, kProjectBufferMs);
        TestSeek(path, rate, channels, false);
        TestSeek(path, rate, channels, true);
        TestLoop(path, rate, channels, 0.05);
        TestLoop(path, rate, channels, 0.5);
        TestToneLoopBoundary(tonePath, rate, channels, 0.05);
        TestToneLoopBoundary(tonePath, rate, channels, 0.5);
        TestLifecycle(path, replacementPath, rate, channels);
    }
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2) return 2;
    const std::filesystem::path output{argv[1]};
    std::filesystem::create_directories(output);
    if (!BASS_Init(0, kRateLow, 0, nullptr, nullptr))
    {
        std::wcerr << L"BASS_Init(no-sound) failed: " << BASS_ErrorGetCode() << L'\n';
        return 3;
    }
    try
    {
        if (!BASS_SetConfig(BASS_CONFIG_BUFFER, kProjectBufferMs) ||
            !BASS_SetConfig(BASS_CONFIG_UPDATEPERIOD, kProjectUpdateMs))
            throw std::runtime_error("could not apply production BASS buffer config");
        for (DWORD rate : {kRateLow, kRateHigh})
            for (DWORD channels : {1u, 2u})
            {
                if (rate != kRateLow)
                {
                    BASS_Free();
                    if (!BASS_Init(0, rate, 0, nullptr, nullptr)) throw std::runtime_error("BASS reinit rate failed");
                    if (!BASS_SetConfig(BASS_CONFIG_BUFFER, kProjectBufferMs) ||
                        !BASS_SetConfig(BASS_CONFIG_UPDATEPERIOD, kProjectUpdateMs))
                        throw std::runtime_error("could not restore production BASS buffer config");
                }
                RunFormat(output, rate, channels);
            }
    }
    catch (const std::exception& error)
    {
        std::cerr << "FAIL: " << error.what() << " BASS=" << BASS_ErrorGetCode() << '\n';
        BASS_Free();
        return 1;
    }
    BASS_Free();
    return 0;
}
