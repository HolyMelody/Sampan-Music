#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <numbers>

// Native/managed EQ contract. BaeSetParametricEqualizer accepts at most ten filters.
// type defaults to Peaking, gainDb to 0 dB, and frequencyHz to 0 (invalid until
// assigned). Frequency is 20 Hz <= f < Nyquist; gain is [-12, +12] dB. Peaking Q is
// conventional dimensionless Q in [0.25, 10], default 0.70710678; it is converted
// to BASS BQF bandwidth in octaves. Shelf slope is [0.1, 1], default 1, and is
// passed to BASS BQF fS. BASS fQ's linear scale [0.1, 1] and fS are BASS-specific
// parameters and cannot be substituted for conventional Q. Shelf Q is unused.
// Legacy ten-band API defaults all gains to 0 dB at 31, 62, 125, 250, 500,
// 1000, 2000, 4000, 8000, and 16000 Hz; it preserves its historical BASS fQ=0.7.
// Processing is attached to mixerHandle when present, otherwise activeHandle.
// FX priority orders volume preamp (10), reverb (1), and BQF EQ (0) on that stream.
// preampDb is clamped to [-24, 0] dB (fallback/default 0); automatic headroom
// reserves the sum of positive filter gains when enabled. This is a conservative
// peak hint, not a hard limiter or true-peak guarantee. No EQ dependency is added.
enum class BaeEqFilterType : int
{
    Peaking = 0,
    LowShelf = 1,
    HighShelf = 2,
};

struct BaeEqFilter final
{
    BaeEqFilterType type{BaeEqFilterType::Peaking};
    double frequencyHz{};
    double gainDb{};
    double q{0.7071067811865476};
    double shelfSlope{1.0};
};

static_assert(sizeof(BaeEqFilterType) == 4);
static_assert(sizeof(BaeEqFilter) == 40);
static_assert(offsetof(BaeEqFilter, type) == 0);
static_assert(offsetof(BaeEqFilter, frequencyHz) == 8);
static_assert(offsetof(BaeEqFilter, gainDb) == 16);
static_assert(offsetof(BaeEqFilter, q) == 24);
static_assert(offsetof(BaeEqFilter, shelfSlope) == 32);

namespace bae_eq
{
    inline constexpr std::size_t MaxFilters = 10;
    inline constexpr double MinFrequencyHz = 20.0;
    inline constexpr double MinGainDb = -12.0;
    inline constexpr double MaxGainDb = 12.0;
    inline constexpr double MinQ = 0.25;
    inline constexpr double MaxQ = 10.0;
    inline constexpr double MinShelfSlope = 0.1;
    inline constexpr double MaxShelfSlope = 1.0;

    inline double BandwidthOctaves(double q, double frequencyHz, double sampleRate) noexcept
    {
        const double w0 = 2.0 * std::numbers::pi * frequencyHz / sampleRate;
        if (!(w0 > 0.0 && w0 < std::numbers::pi)) return 0.0;
        return (2.0 / std::numbers::ln2) * std::asinh(1.0 / (2.0 * q)) * std::sin(w0) / w0;
    }

    inline bool Validate(const BaeEqFilter& filter, double sampleRate) noexcept
    {
        if (!std::isfinite(sampleRate) || sampleRate <= 0.0 ||
            !std::isfinite(filter.frequencyHz) || filter.frequencyHz < MinFrequencyHz ||
            filter.frequencyHz >= sampleRate * 0.5 || !std::isfinite(filter.gainDb) ||
            filter.gainDb < MinGainDb || filter.gainDb > MaxGainDb) return false;
        switch (filter.type)
        {
        case BaeEqFilterType::Peaking:
        {
            if (!std::isfinite(filter.q) || filter.q < MinQ || filter.q > MaxQ) return false;
            const double bandwidth = BandwidthOctaves(filter.q, filter.frequencyHz, sampleRate);
            // BASS BQF accepts 0.1 <= fBandwidth < 10. Keep a margin at the upper edge.
            return bandwidth >= 0.1 && bandwidth < 9.9;
        }
        case BaeEqFilterType::LowShelf:
        case BaeEqFilterType::HighShelf:
            return std::isfinite(filter.shelfSlope) && filter.shelfSlope >= MinShelfSlope &&
                filter.shelfSlope <= MaxShelfSlope;
        default:
            return false;
        }
    }

    struct Coefficients final
    {
        double b0{}, b1{}, b2{}, a0{1.0}, a1{}, a2{};
    };

    inline Coefficients MakeCoefficients(const BaeEqFilter& filter, double sampleRate) noexcept
    {
        const double w0 = 2.0 * std::numbers::pi * filter.frequencyHz / sampleRate;
        const double cw = std::cos(w0), sw = std::sin(w0);
        const double A = std::pow(10.0, filter.gainDb / 40.0);
        Coefficients c{};
        if (filter.type == BaeEqFilterType::Peaking)
        {
            const double alpha = sw / (2.0 * filter.q);
            c = {1.0 + alpha * A, -2.0 * cw, 1.0 - alpha * A,
                1.0 + alpha / A, -2.0 * cw, 1.0 - alpha / A};
        }
        else
        {
            const double slope = filter.shelfSlope;
            const double alpha = sw * 0.5 * std::sqrt((A + 1.0 / A) * (1.0 / slope - 1.0) + 2.0);
            const double beta = 2.0 * std::sqrt(A) * alpha;
            if (filter.type == BaeEqFilterType::LowShelf)
            {
                c = {A * ((A + 1.0) - (A - 1.0) * cw + beta),
                    2.0 * A * ((A - 1.0) - (A + 1.0) * cw),
                    A * ((A + 1.0) - (A - 1.0) * cw - beta),
                    (A + 1.0) + (A - 1.0) * cw + beta,
                    -2.0 * ((A - 1.0) + (A + 1.0) * cw),
                    (A + 1.0) + (A - 1.0) * cw - beta};
            }
            else
            {
                c = {A * ((A + 1.0) + (A - 1.0) * cw + beta),
                    -2.0 * A * ((A - 1.0) + (A + 1.0) * cw),
                    A * ((A + 1.0) + (A - 1.0) * cw - beta),
                    (A + 1.0) - (A - 1.0) * cw + beta,
                    2.0 * ((A - 1.0) - (A + 1.0) * cw),
                    (A + 1.0) - (A - 1.0) * cw - beta};
            }
        }
        c.b0 /= c.a0; c.b1 /= c.a0; c.b2 /= c.a0;
        c.a1 /= c.a0; c.a2 /= c.a0; c.a0 = 1.0;
        return c;
    }

    inline double ResponseDb(const BaeEqFilter& filter, double sampleRate, double frequencyHz) noexcept
    {
        if (!Validate(filter, sampleRate) || !std::isfinite(frequencyHz) ||
            frequencyHz <= 0.0 || frequencyHz >= sampleRate * 0.5) return 0.0;
        const auto c = MakeCoefficients(filter, sampleRate);
        const double w = 2.0 * std::numbers::pi * frequencyHz / sampleRate;
        const double x1 = std::cos(w), y1 = -std::sin(w);
        const double x2 = std::cos(2.0 * w), y2 = -std::sin(2.0 * w);
        const double nr = c.b0 + c.b1 * x1 + c.b2 * x2;
        const double ni = c.b1 * y1 + c.b2 * y2;
        const double dr = 1.0 + c.a1 * x1 + c.a2 * x2;
        const double di = c.a1 * y1 + c.a2 * y2;
        const double magnitude = std::hypot(nr, ni) / std::hypot(dr, di);
        return 20.0 * std::log10((std::max)(magnitude, 1e-15));
    }

    inline double ResponseDb(const BaeEqFilter* filters, std::size_t count, double sampleRate, double frequencyHz) noexcept
    {
        double total{};
        for (std::size_t i = 0; filters && i < count && i < MaxFilters; ++i)
            total += ResponseDb(filters[i], sampleRate, frequencyHz);
        return total;
    }

    inline double MaxPositiveGainDb(const BaeEqFilter* filters, std::size_t count) noexcept
    {
        double sum{};
        for (std::size_t i = 0; filters && i < count && i < MaxFilters; ++i)
            if (std::isfinite(filters[i].gainDb)) sum += (std::max)(0.0, filters[i].gainDb);
        return sum;
    }
}
