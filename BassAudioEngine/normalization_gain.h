#pragma once

// Included inside the engine namespace, after g_engine. The callback never
// takes the playback mutex. One context belongs to one active float stream.
struct NormalizationDsp final
{
    HSTREAM owner{}; HDSP dsp{}; DWORD channels{}; double coefficient{};
    double current{1.0}; std::atomic<double> target{1.0};
};
std::unique_ptr<NormalizationDsp> g_normalization;
double g_normalizationDb{};

void CALLBACK NormalizationProc(HDSP, DWORD, void *buffer, DWORD length, void *user)
{
    auto &state = *static_cast<NormalizationDsp *>(user);
    auto *samples = static_cast<float *>(buffer);
    const DWORD count = length / sizeof(float);
    const double target = state.target.load(std::memory_order_relaxed);
    for (DWORD frame = 0; frame < count; frame += state.channels)
    {
        state.current = target + (state.current - target) * state.coefficient;
        for (DWORD ch = 0; ch < state.channels && frame + ch < count; ++ch)
            samples[frame + ch] *= static_cast<float>(state.current);
    }
}

void DetachNormalizationForUnsafe(std::unique_ptr<NormalizationDsp> &state)
{
    if (!state) return;
    BASS_ChannelRemoveDSP(state->owner, state->dsp);
    state.reset();
}

std::unique_ptr<NormalizationDsp> AttachNormalizationForUnsafe(HSTREAM handle, double gainDb, bool startAtUnity = false)
{
    if (!handle || std::abs(gainDb) < 0.000001) return {};
    BASS_CHANNELINFO info{};
    if (!BASS_ChannelGetInfo(handle, &info) || !info.freq || !info.chans) return {};
    auto state = std::make_unique<NormalizationDsp>();
    state->owner = handle; state->channels = info.chans;
    state->coefficient = std::exp(-1.0 / (0.2 * info.freq));
    const double target = std::pow(10.0, gainDb / 20.0);
    state->current = startAtUnity ? 1.0 : target;
    state->target.store(target);
    state->dsp = BASS_ChannelSetDSP(state->owner, NormalizationProc, state.get(), 100);
    return state->dsp ? std::move(state) : nullptr;
}

void DetachNormalizationUnsafe() { DetachNormalizationForUnsafe(g_normalization); }
void AttachNormalizationUnsafe()
{
    DetachNormalizationUnsafe();
    g_normalization = AttachNormalizationForUnsafe(g_engine.activeHandle, g_normalizationDb);
}
