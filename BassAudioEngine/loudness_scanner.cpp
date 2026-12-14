#include "pch.h"
#include "bass_audio_engine_exports.h"
#include <cmath>
#include <memory>

// Minimal dynamic bindings to the installed official BASSloud 2.4 add-on.
// Integrated loudness uses EBU R128 gating; peak is the measured true peak (dBTP).
namespace
{
    using StartProc = DWORD(WINAPI *)(DWORD, DWORD, int);
    using StopProc = BOOL(WINAPI *)(DWORD);
    using LevelProc = BOOL(WINAPI *)(DWORD, DWORD, float *);
    struct LoudApi
    {
        HMODULE module{}; StartProc start{}; StopProc stop{}; LevelProc level{};
        LoudApi()
        {
            std::array<wchar_t, 32768> path{};
            HMODULE self{};
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&BaeLoudnessOpen), &self);
            GetModuleFileNameW(self, path.data(), static_cast<DWORD>(path.size()));
            module = LoadLibraryExW((std::filesystem::path(path.data()).parent_path() / L"bassloud.dll").c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (!module) return;
            start = reinterpret_cast<StartProc>(GetProcAddress(module, "BASS_Loudness_Start"));
            stop = reinterpret_cast<StopProc>(GetProcAddress(module, "BASS_Loudness_Stop"));
            level = reinterpret_cast<LevelProc>(GetProcAddress(module, "BASS_Loudness_GetLevel"));
        }
    };
    LoudApi &Api() { static LoudApi api; return api; }
    struct Scan
    {
        HSTREAM stream{}; DWORD meter{}; bool ended{}; bool failed{};
        std::array<float, 8192> buffer{};
        ~Scan() { if (stream) BASS_StreamFree(stream); if (meter) Api().stop(meter); }
    };
}

void *WINAPI BaeLoudnessOpen(const wchar_t *path)
{
    if (!path || !Api().start || !Api().stop || !Api().level) return nullptr;
    // BASS device selection is thread-local. Never alter the rendering device.
    if (!BASS_SetDevice(0))
    {
        if (!BASS_Init(0, 44100, 0, nullptr, nullptr) && BASS_ErrorGetCode() != BASS_ERROR_ALREADY) return nullptr;
        if (!BASS_SetDevice(0)) return nullptr;
    }
    auto scan = std::make_unique<Scan>();
    scan->stream = BASS_StreamCreateFile(FALSE, path, 0, 0, BASS_UNICODE | BASS_SAMPLE_FLOAT | BASS_STREAM_DECODE);
    if (!scan->stream) return nullptr;
    scan->meter = Api().start(scan->stream, 1 | 4 | 8, 0);
    if (!scan->meter) return nullptr;
    return scan.release();
}

int WINAPI BaeLoudnessRead(void *context)
{
    auto *scan = static_cast<Scan *>(context);
    if (!scan || scan->failed) return -1;
    if (scan->ended) return 1;
    const DWORD got = BASS_ChannelGetData(scan->stream, scan->buffer.data(), static_cast<DWORD>(sizeof(scan->buffer)));
    if (got == static_cast<DWORD>(-1))
    {
        scan->failed = BASS_ErrorGetCode() != BASS_ERROR_ENDED;
        scan->ended = !scan->failed;
        return scan->failed ? -1 : 1;
    }
    if (!got) { scan->failed = true; return -1; }
    return 0;
}

BOOL WINAPI BaeLoudnessResult(void *context, double *integratedLufs, double *peakDbfs)
{
    auto *scan = static_cast<Scan *>(context);
    if (!scan || !scan->ended || scan->failed) return FALSE;
    float integrated{}, peak{}, truePeak{};
    if (!Api().level(scan->meter, 1, &integrated) || !Api().level(scan->meter, 4, &peak) || !Api().level(scan->meter, 8, &truePeak)) return FALSE;
    if (!std::isfinite(integrated) || !std::isfinite(peak) || !std::isfinite(truePeak)) return FALSE;
    if (integratedLufs) *integratedLufs = integrated;
    // BASSloud peak modes return linear amplitude, unlike the LUFS modes.
    const double amplitude = (std::max)(peak, truePeak);
    if (amplitude <= 0) return FALSE;
    if (peakDbfs) *peakDbfs = 20.0 * std::log10(amplitude);
    return TRUE;
}

void WINAPI BaeLoudnessClose(void *context) { delete static_cast<Scan *>(context); }
