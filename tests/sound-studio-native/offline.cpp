// Compile the production implementation in this translation unit so its exact DSP
// chain can be exercised using decode-only streams and BASS's no-sound device.
#include "../../BassAudioEngine/bass_audio_engine.cpp"
#include <fstream>
#include <iostream>
#include <numbers>
#include <stdexcept>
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
        const std::wstring wave = std::wstring(argv[1]) + L"/fixture.wav";
        for (int band = 0; band < 10; ++band)
        {
            Tone(wave, _eqCenters[band]);
            g_engine.eqEnabled = false; g_engine.reverbWetMix = 0;
            const double baseline = Rms(Render(wave));
            g_engine.eqGains.fill(0); g_engine.eqGains[band] = 6;
            g_engine.eqEnabled = true; g_engine.eqAutoHeadroom = false; g_engine.eqPreampDb = 0;
            const double boosted = Rms(Render(wave));
            Check(std::abs(20 * std::log10(boosted / baseline) - 6) < .35, "octave band center gain +6 dB");
            g_engine.eqAutoHeadroom = true;
            const double protectedLevel = Rms(Render(wave));
            Check(std::abs(20 * std::log10(protectedLevel / baseline)) < .35, "automatic preamp offsets boost");
        }
        g_engine.eqEnabled = false; g_engine.reverbWetMix = 0;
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
        BaeSetEqualizer10Ex(TRUE, NAN, INFINITY, -99, 99, 0, 0, 0, 0, 0, 0, NAN, TRUE);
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
