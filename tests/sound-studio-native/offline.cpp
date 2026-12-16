// Compile the production implementation in this translation unit so its exact DSP
// chain can be exercised using decode-only streams and BASS's no-sound device.
#include "../../BassAudioEngine/bass_audio_engine.cpp"
#include <fstream>
#include <iostream>
#include <numbers>
#include <stdexcept>
#include <chrono>
#include <utility>
#include <vector>

namespace
{
    int checks{};
    void Check(bool condition, const char* name)
    {
        if (!condition) throw std::runtime_error(name);
        ++checks;
        std::cout << "PASS " << name << '\n';
    }

    void SetLegacyEq(bool enabled, const std::array<double, 10>& gains, double preamp = 0.0, bool autoHeadroom = false)
    {
        BaeSetEqualizer10Ex(enabled ? TRUE : FALSE, gains[0], gains[1], gains[2], gains[3], gains[4],
            gains[5], gains[6], gains[7], gains[8], gains[9], preamp, autoHeadroom ? TRUE : FALSE);
    }

    void Tone(const std::wstring& path, double frequency, bool tail = false)
    {
        const int sampleRate = 44100, count = sampleRate * 4;
        std::ofstream file(path, std::ios::binary);
        auto u32 = [&](unsigned value) { file.write(reinterpret_cast<const char*>(&value), 4); };
        auto u16 = [&](unsigned short value) { file.write(reinterpret_cast<const char*>(&value), 2); };
        file.write("RIFF", 4); u32(36 + count * 4); file.write("WAVEfmt ", 8);
        u32(16); u16(1); u16(2); u32(sampleRate); u32(sampleRate * 4); u16(4); u16(16);
        file.write("data", 4); u32(count * 4);
        for (int i = 0; i < count; ++i)
        {
            const auto sample = static_cast<short>((tail && i >= sampleRate * 2) ? 0 :
                6000 * std::sin(2 * std::numbers::pi * frequency * i / sampleRate));
            u16(static_cast<unsigned short>(sample)); u16(static_cast<unsigned short>(sample));
        }
    }

    std::vector<float> Render(const std::wstring& path, double speed = 1, double pitch = 0)
    {
        FreeStreamsUnsafe();
        g_engine.pitchSemitones = pitch;
        double duration{};
        if (!BuildStreamSetUnsafe(path.c_str(), FALSE, FALSE, speed, pitch,
            g_engine.mainHandle, g_engine.fxHandle, g_engine.activeHandle, duration))
            throw std::runtime_error("create decode-only source");
        g_engine.mixerHandle = BASS_Mixer_StreamCreate(44100, 2, BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT);
        if (!g_engine.mixerHandle || !BASS_Mixer_StreamAddChannel(g_engine.mixerHandle,
            g_engine.activeHandle, BASS_MIXER_CHAN_NORAMPIN)) throw std::runtime_error("decode-only mixer");
        ApplyEqualizerUnsafe();
        std::vector<float> result, block(8192);
        for (;;)
        {
            const DWORD read = BASS_ChannelGetData(g_engine.mixerHandle, block.data(),
                static_cast<DWORD>(block.size() * sizeof(float)));
            if (read == static_cast<DWORD>(-1) || read == 0) break;
            result.insert(result.end(), block.begin(), block.begin() + read / sizeof(float));
            if (result.size() > 44100 * 2 * (4.0 / speed + 2)) throw std::runtime_error("unbounded decode");
        }
        for (float value : result) if (!std::isfinite(value)) throw std::runtime_error("non-finite PCM");
        return result;
    }

    template <typename Change>
    std::pair<std::vector<float>, double> RenderWithChange(
        const std::wstring& path, size_t changeFrame, Change&& change)
    {
        FreeStreamsUnsafe();
        g_engine.pitchSemitones = 0;
        double duration{};
        if (!BuildStreamSetUnsafe(path.c_str(), FALSE, FALSE, 1.0, 0.0,
            g_engine.mainHandle, g_engine.fxHandle, g_engine.activeHandle, duration))
            throw std::runtime_error("create transition decode-only source");
        g_engine.mixerHandle = BASS_Mixer_StreamCreate(44100, 2, BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT);
        if (!g_engine.mixerHandle || !BASS_Mixer_StreamAddChannel(g_engine.mixerHandle,
            g_engine.activeHandle, BASS_MIXER_CHAN_NORAMPIN)) throw std::runtime_error("transition mixer");
        ApplyEqualizerUnsafe();

        std::vector<float> result, block(4096);
        bool changed{};
        double applyMicros{};
        for (;;)
        {
            const size_t frames = result.size() / 2;
            if (!changed && frames >= changeFrame)
            {
                const auto start = std::chrono::steady_clock::now();
                change();
                applyMicros = std::chrono::duration<double, std::micro>(
                    std::chrono::steady_clock::now() - start).count();
                changed = true;
            }
            size_t requestedSamples = block.size();
            if (!changed) requestedSamples = (std::min)(requestedSamples, (changeFrame - frames) * 2);
            const DWORD read = BASS_ChannelGetData(g_engine.mixerHandle, block.data(),
                static_cast<DWORD>(requestedSamples * sizeof(float)));
            if (read == static_cast<DWORD>(-1) || read == 0) break;
            result.insert(result.end(), block.begin(), block.begin() + read / sizeof(float));
        }
        for (float value : result) if (!std::isfinite(value)) throw std::runtime_error("non-finite transition PCM");
        return {std::move(result), applyMicros};
    }

    struct TransitionMetrics final
    {
        double boundaryDiscontinuity{};
        double earlyResidualRms{};
        double transitionPeakDbfs{};
        double applyMicros{};
        size_t activeHandles{};
    };

    TransitionMetrics MeasureTransition(const std::vector<float>& from,
        const std::vector<float>& to, const std::vector<float>& changed, size_t frame, double applyMicros)
    {
        if (from.size() != to.size() || from.size() != changed.size() || frame == 0 || frame * 2 >= to.size())
            throw std::runtime_error("invalid transition capture");
        const size_t sample = frame * 2;
        const double expectedStep = to[sample] - to[sample - 1];
        const double actualStep = changed[sample] - changed[sample - 1];
        const size_t residualEnd = (std::min)(to.size(), sample + 4410 * 2);
        double residualSquare{};
        double peak{};
        for (size_t i = sample; i < residualEnd; ++i)
        {
            const double residual = changed[i] - to[i];
            residualSquare += residual * residual;
            peak = (std::max)(peak, std::abs(static_cast<double>(changed[i])));
        }
        size_t active{};
        for (const HFX handle : g_engine.eqHandles) if (handle != 0) ++active;
        return {std::abs(actualStep - expectedStep),
            std::sqrt(residualSquare / (residualEnd - sample)),
            20.0 * std::log10((std::max)(peak, 1e-15)), applyMicros, active};
    }

    template <typename SetFrom, typename SetTo>
    void ReportTransition(const char* name, const std::wstring& path, SetFrom&& setFrom, SetTo&& setTo)
    {
        setFrom();
        const auto from = Render(path);
        setTo();
        const auto to = Render(path);
        setFrom();
        auto [changed, applyMicros] = RenderWithChange(path, 44100, setTo);
        const auto metrics = MeasureTransition(from, to, changed, 44100, applyMicros);
        std::cout << "TRANSITION " << name
            << " boundaryDelta=" << metrics.boundaryDiscontinuity
            << " residualRms=" << metrics.earlyResidualRms
            << " peakDbfs=" << metrics.transitionPeakDbfs
            << " applyUs=" << metrics.applyMicros
            << " activeFx=" << metrics.activeHandles << '\n';
    }

    double Rms(const std::vector<float>& pcm, double from = .5, double to = 1.5)
    {
        const size_t begin = static_cast<size_t>(from * 44100) * 2;
        const size_t end = (std::min)(pcm.size(), static_cast<size_t>(to * 44100) * 2);
        if (begin >= end) throw std::runtime_error("missing PCM window");
        double sum{};
        for (size_t i = begin; i < end; ++i) sum += pcm[i] * pcm[i];
        return std::sqrt(sum / (end - begin));
    }

    double Frequency(const std::vector<float>& pcm)
    {
        int first = -1, last = -1, crossings{};
        for (int i = 44100; i < 88200 && i * 2 < static_cast<int>(pcm.size()); ++i)
            if (pcm[(i - 1) * 2] <= 0 && pcm[i * 2] > 0)
            {
                if (first < 0) first = i;
                last = i; ++crossings;
            }
        return (crossings - 1) * 44100.0 / (last - first);
    }
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2) return 2;
    try
    {
        Check(BASS_Init(0, 44100, 0, nullptr, nullptr) != FALSE, "no-sound device; no physical output");
        g_engine.bassInitialized = true;
        Check(BASS_FX_GetVersion() != 0, "BASS FX loads");

        const BaeEqFilter peak{BaeEqFilterType::Peaking, 1000.0, 6.0, 0.7071067811865476, 1.0};
        const BaeEqFilter low{BaeEqFilterType::LowShelf, 200.0, 6.0, 0.7071067811865476, 1.0};
        const BaeEqFilter high{BaeEqFilterType::HighShelf, 4000.0, 6.0, 0.7071067811865476, 1.0};
        Check(bae_eq::Validate(peak, 44100) && bae_eq::Validate(low, 44100) && bae_eq::Validate(high, 44100),
            "valid peak and shelf filter parameters");
        auto boundary = peak; boundary.frequencyHz = 20; boundary.gainDb = -12; boundary.q = 0.25;
        Check(bae_eq::Validate(boundary, 44100), "minimum frequency, gain, and Q accepted");
        boundary = peak; boundary.gainDb = 12; boundary.q = 10;
        Check(bae_eq::Validate(boundary, 44100), "maximum gain and Q accepted");
        boundary = low; boundary.shelfSlope = 0.1;
        Check(bae_eq::Validate(boundary, 44100), "minimum shelf slope accepted");
        boundary = high; boundary.shelfSlope = 1.0;
        Check(bae_eq::Validate(boundary, 44100), "maximum shelf slope accepted");
        auto invalid = peak; invalid.frequencyHz = 22050;
        Check(!bae_eq::Validate(invalid, 44100), "frequency at Nyquist rejected");
        invalid = peak; invalid.gainDb = 12.01;
        Check(!bae_eq::Validate(invalid, 44100), "gain above +12 dB rejected");
        invalid = peak; invalid.q = 0.1;
        Check(!bae_eq::Validate(invalid, 44100), "Q below standard range rejected");
        invalid = peak; invalid.q = 10.01;
        Check(!bae_eq::Validate(invalid, 44100), "Q above standard range rejected");
        invalid = high; invalid.shelfSlope = 0.09;
        Check(!bae_eq::Validate(invalid, 44100), "shelf slope below range rejected");
        invalid = low; invalid.shelfSlope = 1.01;
        Check(!bae_eq::Validate(invalid, 44100), "shelf slope above range rejected");
        const double curveFrequencies[]{1000.0, 2000.0};
        double curveDb[2]{};
        Check(BaeGetEqualizerResponse(&peak, 1, 44100, curveFrequencies, curveDb, 2) &&
            std::abs(curveDb[0] - 6.0) < 0.05 && curveDb[1] < curveDb[0],
            "peaking response curve reports center and shoulder");
        const double shelfCurveFrequencies[]{20.0, 1000.0, 20000.0};
        double lowCurveDb[3]{}, highCurveDb[3]{};
        Check(BaeGetEqualizerResponse(&low, 1, 44100, shelfCurveFrequencies, lowCurveDb, 3) &&
            lowCurveDb[0] > 5.9 && std::abs(lowCurveDb[2]) < 0.1,
            "low shelf response curve reports passband and stopband");
        Check(BaeGetEqualizerResponse(&high, 1, 44100, shelfCurveFrequencies, highCurveDb, 3) &&
            std::abs(highCurveDb[0]) < 0.1 && highCurveDb[2] > 5.9,
            "high shelf response curve reports passband and stopband");
        const double badCurveFrequencies[]{1000.0, 22050.0};
        double untouchedCurveDb[]{123.0, 456.0};
        Check(!BaeGetEqualizerResponse(&peak, 1, 44100, badCurveFrequencies, untouchedCurveDb, 2) &&
            untouchedCurveDb[0] == 123.0 && untouchedCurveDb[1] == 456.0,
            "invalid later response frequency leaves the whole output untouched");
        double peakHint{};
        Check(BaeEstimateEqualizerPeak(&peak, 1, 44100, -0.2, 0.0, TRUE, &peakHint) &&
            peakHint <= -0.19 && peakHint >= -0.21, "automatic headroom reserves positive filter gain");
        Check(BaeEstimateEqualizerPeak(&peak, 1, 44100, -0.2, 0.0, FALSE, &peakHint) &&
            std::abs(peakHint - 5.8) < 1e-9, "manual peak hint reports boost risk");
        Check(BaeSetParametricEqualizer(TRUE, &peak, 1, 0, TRUE), "valid parameter EQ accepted before stream");
        Check(!BaeSetParametricEqualizer(TRUE, &invalid, 1, 0, TRUE), "invalid parameter EQ rejected");
        Check(!BaeSetParametricEqualizer(TRUE, nullptr, static_cast<DWORD>(bae_eq::MaxFilters + 1), 0, TRUE),
            "filter count above ten rejected");

        const std::wstring wave = std::wstring(argv[1]) + L"/fixture.wav";
        for (int band = 0; band < 10; ++band)
        {
            Tone(wave, _eqCenters[band]);
            SetLegacyEq(false, {}); g_engine.reverbWetMix = 0;
            const double baseline = Rms(Render(wave));
            std::array<double, 10> bandGains{}; bandGains[band] = 6;
            SetLegacyEq(true, bandGains);
            const double boosted = Rms(Render(wave));
            Check(std::abs(20 * std::log10(boosted / baseline) - 6) < .35, "octave band center gain +6 dB");
            SetLegacyEq(true, bandGains, 0, true);
            const double protectedLevel = Rms(Render(wave));
            Check(std::abs(20 * std::log10(protectedLevel / baseline)) < .35, "automatic preamp offsets boost");
        }
        SetLegacyEq(false, {}); g_engine.reverbWetMix = 0;
        Tone(wave, 1000);
        const double parametricBaseline = Rms(Render(wave));
        Check(BaeSetParametricEqualizer(TRUE, &peak, 1, 0, FALSE), "production parameter EQ accepts validated peak");
        const double peakBaseline = Rms(Render(wave));
        Check(std::abs(20 * std::log10(peakBaseline / parametricBaseline) - 6.0) < 0.4,
            "production BQF peaking filter applies center gain");
        Tone(wave, 100);
        SetLegacyEq(false, {});
        const double lowBaseline = Rms(Render(wave));
        Check(BaeSetParametricEqualizer(TRUE, &low, 1, 0, FALSE), "production parameter EQ accepts low shelf");
        const double lowBoost = Rms(Render(wave));
        Check(std::abs(20 * std::log10(lowBoost / lowBaseline) - 6.0) < 0.5,
            "production low shelf applies low-frequency gain");
        Tone(wave, 10000);
        SetLegacyEq(false, {});
        const double highBaseline = Rms(Render(wave));
        Check(BaeSetParametricEqualizer(TRUE, &high, 1, 0, FALSE), "production parameter EQ accepts high shelf");
        const double highBoost = Rms(Render(wave));
        Check(std::abs(20 * std::log10(highBoost / highBaseline) - 6.0) < 0.5,
            "production high shelf applies high-frequency gain");
        SetLegacyEq(false, {});

        Tone(wave, 1000);
        const BaeEqFilter peakA{BaeEqFilterType::Peaking, 1000, 6, 0.7071067811865476, 1};
        const BaeEqFilter peakFrequencyB{BaeEqFilterType::Peaking, 2000, 6, 0.7071067811865476, 1};
        const BaeEqFilter peakGainB{BaeEqFilterType::Peaking, 1000, -6, 0.7071067811865476, 1};
        const BaeEqFilter shelfB{BaeEqFilterType::LowShelf, 500, 6, 0.7071067811865476, 1};
        auto setPeakA = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0, FALSE)) throw std::runtime_error("set transition A"); };
        auto setFrequencyB = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakFrequencyB, 1, 0, FALSE)) throw std::runtime_error("set frequency B"); };
        auto setGainB = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakGainB, 1, 0, FALSE)) throw std::runtime_error("set gain B"); };
        auto setShelfB = [&] { if (!BaeSetParametricEqualizer(TRUE, &shelfB, 1, 0, FALSE)) throw std::runtime_error("set type B"); };
        setPeakA();
        const auto beforeFailedApply = Render(wave);
        const auto committedFilters = g_engine.eqFilters;
        const auto committedHandles = g_engine.eqHandles;
        const BaeEqFilter failPair[]{peakA, peakFrequencyB};
        g_testFailEqualizerFxAfter = 1;
        Check(!BaeSetParametricEqualizer(TRUE, failPair, 2, 0, FALSE), "injected second FX allocation failure is reported");
        g_testFailEqualizerFxAfter = -1;
        Check(g_engine.eqFilterCount == 1 && g_engine.eqFilters[0].frequencyHz == committedFilters[0].frequencyHz &&
            g_engine.eqFilters[0].gainDb == committedFilters[0].gainDb && g_engine.eqHandles == committedHandles,
            "failed FX transaction preserves prior configuration and handles");
        const auto afterFailedApply = Render(wave);
        Check(afterFailedApply == beforeFailedApply, "failed FX transaction preserves rendered output");
        const auto parameterFailureHandles = g_engine.eqHandles;
        g_testFailEqualizerParametersAfter = 1;
        Check(!BaeSetParametricEqualizer(TRUE, failPair, 2, -3, FALSE),
            "injected BQF parameter failure after preamp is reported");
        g_testFailEqualizerParametersAfter = -1;
        Check(g_engine.eqHandles == parameterFailureHandles && g_engine.eqPreampDb == 0 &&
            g_engine.eqFilterCount == 1, "parameter failure preserves prior handles and configuration");
        Check(Render(wave) == beforeFailedApply, "parameter failure removes temporary preamp and filters");
        Check(!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0.01, FALSE),
            "native rejects positive preamp rather than clamping");
        ReportTransition("frequency", wave, setPeakA, setFrequencyB);
        ReportTransition("gain", wave, setPeakA, setGainB);
        ReportTransition("filter-type", wave, setPeakA, setShelfB);

        auto setUnitGain = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0, FALSE)) throw std::runtime_error("set unit gain"); };
        auto setPreampB = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, -6, FALSE)) throw std::runtime_error("set preamp"); };
        ReportTransition("preamp", wave, setUnitGain, setPreampB);
        auto setBypassA = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0, FALSE)) throw std::runtime_error("set bypass A"); };
        auto setBypassB = [&] { if (!BaeSetParametricEqualizer(FALSE, &peakA, 1, 0, FALSE)) throw std::runtime_error("set bypass B"); };
        ReportTransition("global-bypass", wave, setBypassA, setBypassB);

        const BaeEqFilter pairA[]{peakA, {BaeEqFilterType::Peaking, 1000, 6, 0.7071067811865476, 1}};
        const BaeEqFilter pairB[]{peakA, {BaeEqFilterType::Peaking, 1000, 0, 0.7071067811865476, 1}};
        auto setPairA = [&] { if (!BaeSetParametricEqualizer(TRUE, pairA, 2, 0, FALSE)) throw std::runtime_error("set enabled pair"); };
        auto setPairB = [&] { if (!BaeSetParametricEqualizer(TRUE, pairB, 2, 0, FALSE)) throw std::runtime_error("disable one filter"); };
        ReportTransition("single-filter-disable", wave, setPairA, setPairB);

        std::array<double, 10> legacyBands{}; legacyBands[5] = 6;
        auto setLegacyA = [&] { SetLegacyEq(true, legacyBands); };
        auto setLegacyB = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0, FALSE)) throw std::runtime_error("switch to parametric"); };
        ReportTransition("legacy-to-parametric", wave, setLegacyA, setLegacyB);
        auto setParametricA = [&] { if (!BaeSetParametricEqualizer(TRUE, &peakA, 1, 0, FALSE)) throw std::runtime_error("switch from parametric"); };
        auto setLegacyBAgain = [&] { SetLegacyEq(true, legacyBands); };
        ReportTransition("parametric-to-legacy", wave, setParametricA, setLegacyBAgain);

        const BaeEqFilter rapidA{BaeEqFilterType::Peaking, 1000, 0, 0.7071067811865476, 1};
        auto setRapidA = [&] { if (!BaeSetParametricEqualizer(TRUE, &rapidA, 1, 0, FALSE)) throw std::runtime_error("set rapid A"); };
        auto setRapidB = [&]
        {
            for (int i = 0; i < 12; ++i)
            {
                const BaeEqFilter intermediate{BaeEqFilterType::Peaking,
                    (i % 2) ? 2000.0 : 1000.0, (i % 2) ? 6.0 : -6.0, 0.7071067811865476, 1};
                if (!BaeSetParametricEqualizer(TRUE, &intermediate, 1, 0, FALSE)) throw std::runtime_error("rapid EQ update");
            }
            const BaeEqFilter final{BaeEqFilterType::Peaking, 1000, 0, 0.7071067811865476, 1};
            if (!BaeSetParametricEqualizer(TRUE, &final, 1, 0, FALSE)) throw std::runtime_error("rapid EQ final");
        };
        ReportTransition("rapid-12-updates", wave, setRapidA, setRapidB);

        Tone(wave, 440);
        for (double speed : {.25, .5, .75, 1., 1.25, 1.5, 2.}) for (double pitch : {-6., 0., 6.})
        {
            const auto pcm = Render(wave, speed, pitch);
            const double expectedHz = 440 * std::pow(2., pitch / 12.);
            Check(std::abs(Frequency(pcm) / expectedHz - 1) < .015, "pitch independent of tempo");
            Check(std::abs(pcm.size() / 88200. / (4. / speed) - 1) < .08, "tempo changes duration");
        }
        Tone(wave, 440, true);
        g_engine.reverbWetMix = 0;
        const auto dry = Render(wave);
        BaeSetSoundField(.6);
        const auto wet = Render(wave);
        Check(Rms(dry, 2.05, 2.3) < 1e-7, "dry fixture tail silent");
        Check(Rms(wet, 2.05, 2.3) > 1e-5, "production reverb produces decay with EQ off");
        Check(g_engine.reverbHandle != 0, "reverb attached");
        BaeSetSoundField(0);
        Check(g_engine.reverbHandle == 0, "reverb bypass removes effect");
        SetLegacyEq(true, {NAN, INFINITY, -99, 99, 0, 0, 0, 0, 0, 0}, NAN, true);
        Check(g_engine.eqGains[0] == 0 && g_engine.eqGains[1] == 0 &&
            g_engine.eqGains[2] == -12 && g_engine.eqGains[3] == 12, "invalid EQ gains sanitized");
        BaeSetPitch(NAN); Check(g_engine.pitchSemitones == 0, "invalid pitch sanitized");
        BaeSetSoundField(NAN); Check(g_engine.reverbWetMix == 0, "invalid reverb sanitized");
        for (int i = 0; i < 20; ++i)
        {
            BaeSetSoundField(.25); Render(wave); FreeStreamsUnsafe();
            if (g_engine.reverbHandle || g_engine.eqOwner) throw std::runtime_error("stale DSP owner");
        }
        Check(true, "20 effect load/free cycles");
        BaeShutdown();
        std::cout << "TOTAL " << checks << " passed; output-device playback NOT RUN\n";
        return 0;
    }
    catch (const std::exception& error)
    {
        std::cerr << "FAIL " << error.what() << " BASS=" << BASS_ErrorGetCode() << '\n';
        BaeShutdown();
        return 1;
    }
}
