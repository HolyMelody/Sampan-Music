#include "../../BassAudioEngine/bass.h"
#include "../../BassAudioEngine/bass_fx.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <numbers>
#include <stdexcept>
#include <string_view>

namespace
{
    constexpr int kRate = 44100;
    constexpr size_t kMaxBeats = 256;

    enum class Signal { ImpulseClick, LowKick, DrumMix, HighHat, SingleBeat, ReportedClick };
    struct Fixture
    {
        std::string_view name;
        Signal signal;
        double bpm;
        double seconds;
    };
    constexpr std::array kFixtures{
        Fixture{"impulse-click-120", Signal::ImpulseClick, 120.0, 8.0},
        Fixture{"low-kick-100", Signal::LowKick, 100.0, 12.0},
        Fixture{"kick-snare-hat-128", Signal::DrumMix, 128.0, 12.0},
        Fixture{"high-hat-120", Signal::HighHat, 120.0, 8.0},
        Fixture{"single-beat-120", Signal::SingleBeat, 120.0, 8.0},
        Fixture{"reported-180hz-click-120", Signal::ReportedClick, 120.0, 30.0},
    };

    struct BeatResults { std::array<double, kMaxBeats> positions{}; size_t count{}; bool overflow{}; };
    void CALLBACK BeatProc(DWORD, double beatPosition, void* user)
    {
        auto& result = *static_cast<BeatResults*>(user);
        if (result.count == result.positions.size()) { result.overflow = true; return; }
        result.positions[result.count++] = beatPosition;
    }

    void Write16(std::ofstream& file, uint16_t value) { file.write(reinterpret_cast<const char*>(&value), sizeof(value)); }
    void Write32(std::ofstream& file, uint32_t value) { file.write(reinterpret_cast<const char*>(&value), sizeof(value)); }

    void WriteFixture(const std::filesystem::path& path, int channels, const Fixture& fixture)
    {
        const int frames = static_cast<int>(kRate * fixture.seconds);
        const auto dataBytes = static_cast<uint32_t>(frames * channels * sizeof(int16_t));
        std::ofstream file(path, std::ios::binary);
        file.write("RIFF", 4); Write32(file, 36 + dataBytes); file.write("WAVEfmt ", 8);
        Write32(file, 16); Write16(file, 1); Write16(file, static_cast<uint16_t>(channels));
        Write32(file, kRate); Write32(file, kRate * channels * sizeof(int16_t));
        Write16(file, static_cast<uint16_t>(channels * sizeof(int16_t))); Write16(file, 16);
        file.write("data", 4); Write32(file, dataBytes);

        const double beatSeconds = 60.0 / fixture.bpm;
        for (int frame = 0; frame < frames; ++frame)
        {
            const double time = static_cast<double>(frame) / kRate;
            double sample = 0;
            for (int beat = 0; beat < static_cast<int>(fixture.seconds / beatSeconds); ++beat)
            {
                const double sinceBeat = time - beat * beatSeconds;
                if (sinceBeat < 0 || sinceBeat > 0.12) continue;
                if (fixture.signal == Signal::SingleBeat && beat != 0) continue;
                switch (fixture.signal)
                {
                case Signal::ImpulseClick:
                    if (sinceBeat < 0.004) sample += 0.75 * std::exp(-sinceBeat * 900.0);
                    break;
                case Signal::ReportedClick:
                    // Mirrors the 30-second 180 Hz cosine click fixture used in the report.
                    if (sinceBeat < 0.05) sample += 0.4 * std::exp(-sinceBeat * 180.0) *
                        std::cos(2 * std::numbers::pi * 180.0 * sinceBeat);
                    break;
                case Signal::LowKick:
                case Signal::DrumMix:
                {
                    const bool snareBeat = fixture.signal == Signal::DrumMix && (beat % 4 == 1 || beat % 4 == 3);
                    const double amplitude = snareBeat ? 0.4 : 0.9;
                    const double frequency = 70.0 + 35.0 * std::exp(-sinceBeat * 35.0);
                    sample += amplitude * std::exp(-sinceBeat * 35.0) *
                        std::sin(2 * std::numbers::pi * frequency * sinceBeat);
                    if (fixture.signal == Signal::DrumMix && sinceBeat < 0.025)
                        sample += 0.2 * std::exp(-sinceBeat * 110.0) *
                            std::sin(2 * std::numbers::pi * 2200.0 * sinceBeat);
                    break;
                }
                case Signal::HighHat:
                    if (sinceBeat < 0.006) sample += 0.6 * std::exp(-sinceBeat * 320.0) *
                        std::sin(2 * std::numbers::pi * 6000.0 * sinceBeat);
                    break;
                case Signal::SingleBeat:
                    sample += 0.9 * std::exp(-sinceBeat * 35.0) *
                        std::sin(2 * std::numbers::pi * (70.0 + 35.0 * std::exp(-sinceBeat * 35.0)) * sinceBeat);
                    break;
                }
            }
            sample = (std::max)(-0.98, (std::min)(0.98, sample));
            const auto pcm = static_cast<int16_t>(sample * 30000.0);
            for (int channel = 0; channel < channels; ++channel) Write16(file, static_cast<uint16_t>(pcm));
        }
    }

    void RunCase(const std::filesystem::path& path, int channels, const Fixture& fixture, int mode)
    {
        constexpr DWORD flags = BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_STREAM_PRESCAN | BASS_UNICODE;
        const HSTREAM stream = BASS_StreamCreateFile(FALSE, path.c_str(), 0, 0, flags);
        if (!stream) throw std::runtime_error("BASS_StreamCreateFile failed");
        BASS_CHANNELINFO info{};
        if (!BASS_ChannelGetInfo(stream, &info)) throw std::runtime_error("BASS_ChannelGetInfo failed");

        float bpm = -1.0F;
        int bpmError = 0;
        if (mode == 1)
        {
            bpm = BASS_FX_BPM_DecodeGet(stream, 0, fixture.seconds, 60U | (180U << 16), 0, nullptr, nullptr);
            bpmError = BASS_ErrorGetCode();
        }
        int invalidEndError = 0;
        if (mode == 0)
        {
            BeatResults invalidResults{};
            const BOOL invalidRangeAccepted = BASS_FX_BPM_BeatDecodeGet(stream, 0, -1, 0, BeatProc, &invalidResults);
            invalidEndError = BASS_ErrorGetCode();
            if (invalidRangeAccepted || invalidEndError != BASS_ERROR_ILLPARAM)
                throw std::runtime_error("invalid endSec was not rejected as expected");
        }

        BeatResults beats{};
        const BOOL decoded = BASS_FX_BPM_BeatDecodeGet(stream, 0, fixture.seconds, 0, BeatProc, &beats);
        const int beatError = BASS_ErrorGetCode();
        const QWORD positionBytes = BASS_ChannelGetPosition(stream, BASS_POS_BYTE);
        BASS_CHANNELINFO after{};
        const BOOL handleValidAfter = BASS_ChannelGetInfo(stream, &after);
        if (!decoded || beatError != 0 || !handleValidAfter || beats.overflow)
            throw std::runtime_error("BeatDecodeGet, callback capacity, or post-decode handle check failed");
        const BOOL beatStateFreed = BASS_FX_BPM_BeatFree(stream);
        BASS_CHANNELINFO afterFree{};
        if (!beatStateFreed || !BASS_ChannelGetInfo(stream, &afterFree))
            throw std::runtime_error("BeatFree unexpectedly failed or freed the source handle");

        std::cout << "fixture=" << fixture.name << " channels=" << info.chans << " sourceRate=" << info.freq
                  << " sourceBits=" << info.origres << " mode=" << (mode == 0 ? "beat-only" : "bpm-then-beat")
                  << " bpm=" << std::fixed << std::setprecision(3) << bpm << " bpmError=" << bpmError
                  << " invalidEndError=" << invalidEndError << " beatError=" << beatError
                  << " beatCount=" << beats.count << " positionBytes=" << positionBytes << " positions=";
        for (size_t index = 0; index < beats.count; ++index)
            std::cout << (index ? "," : "") << std::setprecision(4) << beats.positions[index];
        std::cout << " handleValidAfter=1 beatFree=1 sourceStillValid=1\n";
        BASS_StreamFree(stream);
    }
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2 || !BASS_Init(0, kRate, 0, nullptr, nullptr))
    {
        std::wcerr << L"BASS_Init failed: " << BASS_ErrorGetCode() << L'\n';
        return 2;
    }
    std::wcout << L"BASS=" << std::hex << BASS_GetVersion() << L" BASS_FX=" << BASS_FX_GetVersion() << L'\n';
    const std::filesystem::path output{argv[1]};
    try
    {
        for (int channels : {1, 2})
            for (const Fixture& fixture : kFixtures)
            {
                const auto path = output / (std::to_string(channels) + "-" + std::string(fixture.name) + ".wav");
                WriteFixture(path, channels, fixture);
                for (int mode = 0; mode < 2; ++mode) RunCase(path, channels, fixture, mode);
            }
    }
    catch (const std::exception& error)
    {
        std::cerr << "FAIL " << error.what() << " BASS=" << BASS_ErrorGetCode() << '\n';
        BASS_Free();
        return 1;
    }
    BASS_Free();
    return 0;
}
