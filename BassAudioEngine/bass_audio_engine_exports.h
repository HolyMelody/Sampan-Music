#pragma once

#include <windows.h>
#include "parametric_equalizer.h"

#ifdef BASSAUDIOENGINE_EXPORTS
#define BAE_API extern "C" __declspec(dllexport)
#else
#define BAE_API extern "C" __declspec(dllimport)
#endif

using BassAudioEngineCallback = void(CALLBACK *)();

BAE_API void WINAPI BaeSetCallbacks(BassAudioEngineCallback playbackEndedCallback, BassAudioEngineCallback playbackFailedCallback);
BAE_API BOOL WINAPI BaeInitialize();
BAE_API void WINAPI BaeShutdown();
BAE_API BOOL WINAPI BaeLoadSong(const wchar_t *path, BOOL isOnline, BOOL isExclusiveMode, double volume, double speed, double *totalSeconds);
BAE_API void WINAPI BaeStop();
BAE_API BOOL WINAPI BaePlay(BOOL isExclusiveMode);
BAE_API void WINAPI BaePause(BOOL isExclusiveMode);
BAE_API void WINAPI BaeSetSpeed(double speed);
BAE_API void WINAPI BaeSetPitch(double semitones);
BAE_API void WINAPI BaeSetSoundField(double wetMix);
BAE_API void WINAPI BaeSetVolume(double volume);
BAE_API double WINAPI BaeGetPositionSeconds();
BAE_API BOOL WINAPI BaeSetPositionSeconds(double targetSeconds);
BAE_API int WINAPI BaeGetLastError();
BAE_API BOOL WINAPI BaeIsLastErrorBusy();
BAE_API BOOL WINAPI BaeGetOutputInfo(wchar_t *text, DWORD capacity);
BAE_API void WINAPI BaeSetEqualizer(BOOL isOn, double band1, double band2, double band3, double band4, double band5);
BAE_API void WINAPI BaeSetEqualizerEx(BOOL isOn, double band1, double band2, double band3, double band4, double band5, double preampDb, BOOL automaticHeadroom);
BAE_API void WINAPI BaeSetEqualizer10Ex(BOOL isOn, double band1, double band2, double band3, double band4, double band5, double band6, double band7, double band8, double band9, double band10, double preampDb, BOOL automaticHeadroom);
BAE_API BOOL WINAPI BaeSetParametricEqualizer(BOOL isOn, const BaeEqFilter *filters, DWORD count, double preampDb, BOOL automaticHeadroom);
BAE_API BOOL WINAPI BaeGetEqualizerResponse(const BaeEqFilter *filters, DWORD count, double sampleRate, const double *frequenciesHz, double *responseDb, DWORD frequencyCount);
BAE_API BOOL WINAPI BaeEstimateEqualizerPeak(const BaeEqFilter *filters, DWORD count, double sampleRate, double sourcePeakDbfs, double preampDb, BOOL automaticHeadroom, double *estimatedPeakDbfs);
BAE_API BOOL WINAPI BaePreloadSong(const wchar_t *path, BOOL isOnline, BOOL isExclusiveMode, double volume, double speed, long long transitionId, double boundaryGapSeconds, double gainDb, double *totalSeconds);
BAE_API void WINAPI BaeSetPreloadGeneration(long long transitionId);
BAE_API BOOL WINAPI BaeConsumePreloadedTransition(long long *transitionId, double *totalSeconds, double *gapMilliseconds);
BAE_API BOOL WINAPI BaeCancelPreload();
BAE_API void *WINAPI BaeLoudnessOpen(const wchar_t *path);
BAE_API int WINAPI BaeLoudnessRead(void *context);
BAE_API BOOL WINAPI BaeLoudnessResult(void *context, double *integratedLufs, double *peakDbfs);
BAE_API void WINAPI BaeLoudnessClose(void *context);
BAE_API void WINAPI BaeSetNormalizationGain(double gainDb);
