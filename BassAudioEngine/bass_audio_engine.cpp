#include "pch.h"

#include "bass_audio_engine_exports.h"

#include <atomic>
#include <cmath>
#include <memory>
#include <condition_variable>
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <functiondiscoverykeys_devpkey.h>
#include <mmreg.h>
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "uuid.lib")

namespace
{
	// =====================================================================
	// WASAPI Exclusive Mode Audio pipeline architecture:
	//
	//   [Source decode stream]
	//       -> [BASS_FX tempo stream] (decode mode, handles speed/pitch)
	//           -> [BASSmix mixer stream] (decode mode, handles resampling + volume)
	//               -> [WASAPI exclusive output] (native device format)
	//
	// In shared mode, the mixer is skipped and fxHandle plays directly.
	//
	// Volume in exclusive mode is applied via BASS_ATTRIB_VOLDSP on the mixer stream.
	// This is a DSP-level volume that modifies PCM samples before they reach WASAPI, avoiding system endpoint volume issues.
	// =====================================================================

	struct EngineState final
	{
		HSTREAM mainHandle{};  // Source decode stream
		HSTREAM fxHandle{};	   // Optional BASS_FX tempo stream
		HSTREAM activeHandle{}; // Tempo stream when active, otherwise source stream
		HSTREAM mixerHandle{}; // BASSmix mixer stream (exclusive mode only, decode mode)
		bool bassInitialized{};
		bool wasapiInitialized{};
		bool pluginsLoaded{};
		bool exclusiveMode{};
		float currentVolume{1.0F};
		std::atomic<BassAudioEngineCallback> playbackEndedCallback{};
		std::atomic<BassAudioEngineCallback> playbackFailedCallback{};
		bool eqEnabled{};
		std::array<float, 10> eqGains{};	  // Legacy ten-band API values, dB.
		std::array<BaeEqFilter, bae_eq::MaxFilters> eqFilters{};
		size_t eqFilterCount{};
		bool eqUsesLegacyBqfQ{};
		HSTREAM eqOwner{};				  // 效果器挂在哪个流上
		std::array<HFX, 10> eqHandles{};	  // Up to ten BASS BQF effect handles.
		HFX eqPreampHandle{};
		double eqPreampDb{};
		bool eqAutoHeadroom{true};
		HFX reverbHandle{};
		double reverbWetMix{};
		double pitchSemitones{};
	};

	EngineState g_engine{};
	std::mutex g_engineMutex{};

#include "normalization_gain.h"

	struct PendingState final
	{
		HSTREAM mainHandle{};
		HSTREAM fxHandle{};
		HSTREAM activeHandle{};
		bool exclusiveMode{};
		double totalSeconds{};
		double gapSeconds{};
		long long transitionId{};
		double normalizationDb{};
		std::unique_ptr<NormalizationDsp> normalization;
	};

	PendingState g_pending{};
	std::atomic<long long> g_desiredPreload{0}, g_transitionReady{0};
	std::atomic<HSTREAM> g_pendingActive{0};
	std::atomic<bool> g_pendingExclusive{false};
	void FreePendingUnsafe();
	void CALLBACK OnMixerQueueSync(HSYNC, DWORD, DWORD, void *) {}

	// 在线流缓冲时 BASS 会报 STALL, 这通常只是网络慢, 不是文件坏.
	// 只有停住很久而且进度一点都不动, 才当成真的失败.
	constexpr int _stallGiveUpSeconds = 12;
	std::atomic<bool> g_stallWatch{false};
	std::atomic<unsigned long long> g_stallGeneration{0};
	std::atomic<bool> g_shuttingDown{false};
	std::mutex g_stallWorkersMutex{};
	std::condition_variable g_stallWorkersFinished{};
	unsigned int g_stallWorkers{};
	unsigned int g_nativeCallbacks{};
	std::mutex g_lifecycleMutex{};

	void InvokePlaybackCallbackSafely(BassAudioEngineCallback callback) noexcept
	{
		if (callback == nullptr) return;
		{
			const std::lock_guard lock{g_stallWorkersMutex};
			if (g_shuttingDown.load(std::memory_order_acquire)) return;
			++g_nativeCallbacks;
		}
		try { callback(); }
		catch (...) { /* Exceptions must not unwind through BASS native callbacks. */ }
		const std::lock_guard lock{g_stallWorkersMutex};
		--g_nativeCallbacks;
		g_stallWorkersFinished.notify_all();
	}

	void FinishStallWorker() noexcept
	{
		const std::lock_guard lock{g_stallWorkersMutex};
		--g_stallWorkers;
		g_stallWorkersFinished.notify_all();
	}

	// -----------------------------------------------------------------
	// Utility: application directory for plugin loading
	// -----------------------------------------------------------------

	[[nodiscard]] std::wstring GetAppDirectory()
	{
		std::array<wchar_t, MAX_PATH> buffer{};
		DWORD length = GetModuleFileNameW(nullptr, buffer.data(), static_cast<DWORD>(buffer.size()));
		if (length == 0) [[unlikely]]
		{
			return {};
		}

		std::filesystem::path appPath{std::wstring_view{buffer.data(), length}};
		return appPath.parent_path().wstring();
	}

	void LoadBassPlugins()
	{
		if (g_engine.pluginsLoaded) [[unlikely]]
		{
			return;
		}

		const std::wstring appDirectory = GetAppDirectory();
		if (appDirectory.empty()) [[unlikely]]
		{
			return;
		}

		constexpr std::array pluginNames{
			L"bassape.dll",
			L"basscd.dll",
			L"bassdsd.dll",
			L"bassflac.dll",
			L"basshls.dll",
			L"bassmidi.dll",
			L"bassopus.dll",
			L"basswebm.dll",
			L"basswv.dll",
		};

		const std::filesystem::path baseDir{appDirectory};
		for (const wchar_t *const name : pluginNames)
		{
			BASS_PluginLoad((baseDir / name).c_str(), 0);
		}

		g_engine.pluginsLoaded = true;
	}

	// -----------------------------------------------------------------
	// BASS initialization
	// -----------------------------------------------------------------

	[[nodiscard]] bool EnsureBassInitialized()
	{
		if (g_engine.bassInitialized) [[likely]]
		{
			return true;
		}

		if (!BASS_Init(-1, 44100, 0, nullptr, nullptr)) [[unlikely]]
		{
			return false;
		}

		// 在线流首字节偶尔很慢, 默认 5 秒太短, 会把人当成坏文件
		BASS_SetConfig(BASS_CONFIG_NET_TIMEOUT, 20000);
		BASS_SetConfig(BASS_CONFIG_NET_READTIMEOUT, 20000);

		// 抗卡顿: 默认缓冲只有 500ms, UI 线程稍一忙就会断音
		BASS_SetConfig(BASS_CONFIG_BUFFER, 1500);
		BASS_SetConfig(BASS_CONFIG_UPDATEPERIOD, 10);
		// 在线流先攒 10 秒再出声, 宁可起播慢一点也不要中途卡
		BASS_SetConfig(BASS_CONFIG_NET_PREBUF, 10000);

		g_engine.bassInitialized = true;
		LoadBassPlugins();
		return true;
	}

	// -----------------------------------------------------------------
	// Sync callbacks
	// -----------------------------------------------------------------

	void CALLBACK OnPlaybackEndedSync(HSYNC, DWORD, DWORD, void *)
	{
		const HSTREAM pending = g_pendingActive.load(std::memory_order_acquire);
		const auto id = g_desiredPreload.load(std::memory_order_acquire);
		if (pending != 0 && id != 0)
		{
			auto expected = 0LL;
			if (g_transitionReady.compare_exchange_strong(expected, id, std::memory_order_acq_rel))
			{
				// Cancellation can race this real-time callback. Publish only if the same
				// queued stream is still armed; otherwise retract the stale notification.
				if (g_desiredPreload.load(std::memory_order_acquire) == id &&
					g_pendingActive.load(std::memory_order_acquire) == pending)
					return; // The mixer queue owns the handoff in both output modes.
				expected = id;
				g_transitionReady.compare_exchange_strong(expected, 0, std::memory_order_acq_rel);
			}
		}
		const BassAudioEngineCallback callback = g_engine.playbackEndedCallback;
		InvokePlaybackCallbackSafely(callback);
	}

	void CALLBACK OnPlaybackFailedSync(HSYNC, DWORD, DWORD, void *)
	{
		const BassAudioEngineCallback callback = g_engine.playbackFailedCallback;
		InvokePlaybackCallbackSafely(callback);
	}

	// BASS_SYNC_STALL: data == 0 means stalled; data == 1 means resumed.
	// 停住时先观察一段时间, 期间有进度就当没事, 一直没进度才报失败.
	void CALLBACK OnStallSync(HSYNC, DWORD channel, DWORD data, void *)
	{
		if (g_shuttingDown.load(std::memory_order_acquire)) return;
		if (data != 0)
		{
			g_stallWatch = false;
			++g_stallGeneration;
			return;
		}

		if (g_stallWatch.exchange(true))
		{
			return;
		}

		const auto generation = ++g_stallGeneration;
		const QWORD startPosition = BASS_ChannelGetPosition(channel, BASS_POS_BYTE);
		// Register before starting the thread. Shutdown closes this gate before it
		// waits, so no detached worker can outlive the managed callback roots.
		const std::lock_guard workerLock{g_stallWorkersMutex};
		if (g_shuttingDown.load(std::memory_order_acquire))
		{
			g_stallWatch = false;
			return;
		}
		++g_stallWorkers;
		try
		{
			std::thread([startPosition, channel, generation]() noexcept
			{
				struct WorkerCompletion final { ~WorkerCompletion() { FinishStallWorker(); } } completion;
				try
				{
					for (int i = 0; i < _stallGiveUpSeconds * 2; ++i)
					{
						std::this_thread::sleep_for(std::chrono::milliseconds(500));
						const std::lock_guard lock{g_engineMutex};
						if (!g_stallWatch.load() || generation != g_stallGeneration.load() || g_engine.activeHandle != channel) return;
						const QWORD position = BASS_ChannelGetPosition(channel, BASS_POS_BYTE);
						if (position != startPosition)
						{
							g_stallWatch = false;
							return;
						}
					}

					BassAudioEngineCallback callback{};
					{
						const std::lock_guard lock{g_engineMutex};
						if (!g_stallWatch.load() || generation != g_stallGeneration.load() || g_engine.activeHandle != channel) return;
						g_stallWatch = false;
						callback = g_engine.playbackFailedCallback;
					}
					InvokePlaybackCallbackSafely(callback);
				}
				catch (...) { g_stallWatch = false; }
			}).detach();
		}
		catch (...)
		{
			--g_stallWorkers;
			g_stallWatch = false;
			g_stallWorkersFinished.notify_all();
		}
	}

	// -----------------------------------------------------------------
	// WASAPI output callback — pulls PCM data from the mixer stream
	// -----------------------------------------------------------------

	DWORD CALLBACK WasapiProc(void *buffer, DWORD length, void *)
	{
		const HSTREAM source = g_engine.mixerHandle;
		if (source == 0) [[unlikely]]
		{
			return 0;
		}

		const DWORD got = BASS_ChannelGetData(source, buffer, length);
		if (got == -1) [[unlikely]]
		{
			return 0;
		}

		return got;
	}

	// -----------------------------------------------------------------
	// Stream creation helpers
	// -----------------------------------------------------------------

	[[nodiscard]] std::string WideToUtf8(const wchar_t *text)
	{
		if (text == nullptr || *text == L'\0')
		{
			return {};
		}
		const int size = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
		if (size <= 0)
		{
			return {};
		}
		std::string result(static_cast<size_t>(size - 1), '\0');
		WideCharToMultiByte(CP_UTF8, 0, text, -1, result.data(), size, nullptr, nullptr);
		return result;
	}

	[[nodiscard]] HSTREAM CreateMainStream(const wchar_t *path, BOOL isOnline, bool decodeOnly = true)
	{
		if (isOnline)
		{
			// BASS_StreamCreateURL 只收 UTF-8 的 char*, 这里必须转换, 不能把 wchar_t* 强转过去
			const std::string url = WideToUtf8(path);
			if (url.empty())
			{
				return 0;
			}
			const DWORD streamFlags = BASS_SAMPLE_FLOAT | (decodeOnly ? BASS_STREAM_DECODE : 0);
			return BASS_StreamCreateURL(url.c_str(), 0, streamFlags, nullptr, nullptr);
		}

		const DWORD streamFlags = BASS_UNICODE | BASS_SAMPLE_FLOAT | BASS_ASYNCFILE | (decodeOnly ? BASS_STREAM_DECODE : 0);
		return BASS_StreamCreateFile(FALSE, path, 0, 0, streamFlags);
	}

	// -----------------------------------------------------------------
	// Query the WASAPI default device's native format
	// -----------------------------------------------------------------

	struct DeviceFormat
	{
		DWORD freq{};
		DWORD chans{};
	};

	[[nodiscard]] bool QueryDefaultDeviceFormat(DeviceFormat &out)
	{
		BASS_WASAPI_DEVICEINFO info{};

		for (DWORD device = 0; BASS_WASAPI_GetDeviceInfo(device, &info); ++device)
		{
			if ((info.flags & BASS_DEVICE_ENABLED) && !(info.flags & BASS_DEVICE_INPUT) && (info.flags & BASS_DEVICE_DEFAULT))
			{
				out.freq = info.mixfreq;
				out.chans = info.mixchans;
				return out.freq > 0 && out.chans > 0;
			}
		}

		return false;
	}

	// -----------------------------------------------------------------
	// Try to find a supported exclusive format for the device.
	// Prefers the source's native format, falls back to the device's default mix format.
	// -----------------------------------------------------------------

	[[nodiscard]] DeviceFormat NegotiateExclusiveFormat(DWORD sourceFreq, DWORD sourceChans)
	{
		// First, try the source's native sample rate + channels
		if (BASS_WASAPI_CheckFormat(-1, sourceFreq, sourceChans, BASS_WASAPI_EXCLUSIVE) == BASS_OK) [[likely]]
		{
			return {sourceFreq, sourceChans};
		}

		// Fall back to device's native format
		DeviceFormat deviceFmt{};
		if (QueryDefaultDeviceFormat(deviceFmt))
		{
			if (BASS_WASAPI_CheckFormat(-1, deviceFmt.freq, deviceFmt.chans, BASS_WASAPI_EXCLUSIVE) == BASS_OK)
			{
				return deviceFmt;
			}
		}

		// Try common sample rates as last resort
		constexpr DWORD commonRates[] = {192000, 96000, 48000, 44100};
		for (const DWORD rate : commonRates)
		{
			if (BASS_WASAPI_CheckFormat(-1, rate, sourceChans, BASS_WASAPI_EXCLUSIVE) == BASS_OK)
			{
				return {rate, sourceChans};
			}
		}

		// Absolute fallback — return device defaults and let WASAPI_Init report if it truly cannot work
		if (deviceFmt.freq > 0)
		{
			return deviceFmt;
		}

		return {sourceFreq, sourceChans};
	}

	// -----------------------------------------------------------------
	// Resource cleanup
	// -----------------------------------------------------------------

	void FreeStreamsUnsafe()
	{
		g_desiredPreload = 0;
		FreePendingUnsafe();
		DetachNormalizationUnsafe();
		g_stallWatch = false;
		++g_stallGeneration;
		// Remove FX while their owner still exists; a reused BASS handle must never inherit stale FX ids.
		if (g_engine.eqOwner != 0)
		{
			if (g_engine.eqPreampHandle != 0) BASS_ChannelRemoveFX(g_engine.eqOwner, g_engine.eqPreampHandle);
			if (g_engine.reverbHandle != 0) BASS_ChannelRemoveFX(g_engine.eqOwner, g_engine.reverbHandle);
			for (const HFX fx : g_engine.eqHandles)
			{
				if (fx != 0) BASS_ChannelRemoveFX(g_engine.eqOwner, fx);
			}
		}
		g_engine.eqHandles.fill(0);
		g_engine.eqPreampHandle = 0;
		g_engine.eqOwner = 0;
		g_engine.reverbHandle = 0;

		if (BASS_WASAPI_IsStarted())
		{
			BASS_WASAPI_Stop(TRUE);
		}

		if (g_engine.wasapiInitialized)
		{
			BASS_WASAPI_Free();
			g_engine.wasapiInitialized = false;
		}

		if (g_engine.mixerHandle != 0)
		{
			BASS_StreamFree(g_engine.mixerHandle);
			g_engine.mixerHandle = 0;
		}

		if (g_engine.fxHandle != 0) [[likely]]
		{
			BASS_StreamFree(g_engine.fxHandle);
			g_engine.fxHandle = 0;
			// Every tempo stream uses FREESOURCE, including exclusive decode streams.
			g_engine.mainHandle = 0;
		}
		g_engine.activeHandle = 0;

		if (g_engine.mainHandle != 0) [[likely]]
		{
			BASS_StreamFree(g_engine.mainHandle);
			g_engine.mainHandle = 0;
		}

		g_engine.exclusiveMode = false;
	}

	void FreePendingUnsafe()
	{
		DetachNormalizationForUnsafe(g_pending.normalization);
		g_pendingActive.store(0, std::memory_order_release);
		g_transitionReady = 0;
		if (g_pending.activeHandle != 0) BASS_Mixer_ChannelRemove(g_pending.activeHandle);
		if (g_pending.fxHandle != 0)
		{
			BASS_StreamFree(g_pending.fxHandle);
		}
		else if (g_pending.mainHandle != 0)
		{
			BASS_StreamFree(g_pending.mainHandle);
		}
		g_pending = {};
	}

	[[nodiscard]] bool BuildStreamSetUnsafe(const wchar_t *path, BOOL isOnline, BOOL isExclusiveMode, double speed, double pitchSemitones, HSTREAM &mainHandle, HSTREAM &fxHandle, HSTREAM &activeHandle, double &totalSeconds)
	{
		mainHandle = CreateMainStream(path, isOnline, true);
		if (mainHandle == 0)
		{
			return false;
		}
		const bool useTempo = std::abs(speed - 1.0) > 0.001 || std::abs(pitchSemitones) > 0.001;
		if (useTempo)
		{
			const DWORD tempoFlags = BASS_FX_FREESOURCE | BASS_STREAM_DECODE;
			fxHandle = BASS_FX_TempoCreate(mainHandle, tempoFlags);
			if (fxHandle == 0)
			{
				BASS_StreamFree(mainHandle);
				mainHandle = 0;
				return false;
			}
			BASS_ChannelSetAttribute(fxHandle, BASS_ATTRIB_TEMPO, static_cast<float>((speed - 1.0) * 100.0));
			BASS_ChannelSetAttribute(fxHandle, BASS_ATTRIB_TEMPO_PITCH, static_cast<float>(pitchSemitones));
		}
		activeHandle = useTempo ? fxHandle : mainHandle;
		const QWORD lengthBytes = BASS_ChannelGetLength(activeHandle, BASS_POS_BYTE);
		totalSeconds = BASS_ChannelBytes2Seconds(activeHandle, lengthBytes);
		return true;
	}

	// -----------------------------------------------------------------
	// Apply volume to the appropriate handle depending on mode
	// -----------------------------------------------------------------

	void ApplyVolumeUnsafe(float volume)
	{
		g_engine.currentVolume = volume;

		if (g_engine.exclusiveMode && g_engine.mixerHandle != 0)
		{
			// In exclusive mode, use BASS_ATTRIB_VOLDSP on the mixer stream.
			// This applies volume as a DSP effect on the PCM data before it
			// reaches WASAPI, so it doesn't touch the system endpoint volume.
			BASS_ChannelSetAttribute(g_engine.mixerHandle, BASS_ATTRIB_VOLDSP, volume);
		}
	else if (!g_engine.exclusiveMode && g_engine.mixerHandle != 0)
	{
		BASS_ChannelSetAttribute(g_engine.mixerHandle, BASS_ATTRIB_VOL, volume);
	}
	else if (g_engine.activeHandle != 0)
		{
			// In shared mode, standard BASS_ATTRIB_VOL works fine
			BASS_ChannelSetAttribute(g_engine.activeHandle, BASS_ATTRIB_VOL, volume);
		}
	}

	// -----------------------------------------------------------------
	// 十段均衡：每段一个 BASS_FX_BFX_PEAKEQ，挂在最终输出的那个流上
	// -----------------------------------------------------------------

	// Octave-spaced centers, 31 Hz through 16 kHz.
	constexpr std::array<float, 10> _eqCenters{31.0F, 62.0F, 125.0F, 250.0F, 500.0F, 1000.0F, 2000.0F, 4000.0F, 8000.0F, 16000.0F};

	void RemoveEqualizerUnsafe()
	{
		if (g_engine.eqOwner != 0)
		{
			if (g_engine.eqPreampHandle != 0)
			{
				BASS_ChannelRemoveFX(g_engine.eqOwner, g_engine.eqPreampHandle);
				g_engine.eqPreampHandle = 0;
			}
			if (g_engine.reverbHandle != 0)
			{
				BASS_ChannelRemoveFX(g_engine.eqOwner, g_engine.reverbHandle);
				g_engine.reverbHandle = 0;
			}
			for (auto &handle : g_engine.eqHandles)
			{
				if (handle != 0)
				{
					BASS_ChannelRemoveFX(g_engine.eqOwner, handle);
					handle = 0;
				}
			}
		}
		g_engine.eqOwner = 0;
	}

	/// <summary>
	/// 把当前增益挂到最终输出流上。
	/// 换歌会重建流，效果器随旧流一起被释放，所以这里先判断 owner 是否还是同一根流。
	/// </summary>
		#ifdef BASSAUDIOENGINE_TEST
	int g_testFailEqualizerFxAfter = -1;
	int g_testFailEqualizerParametersAfter = -1;
	#endif
	bool TryInstallParametricEqualizerUnsafe(HSTREAM target, const BaeEqFilter *filters, size_t count, bool enabled, double preampDb, bool automaticHeadroom)
	{
		std::array<HFX, bae_eq::MaxFilters> candidate{}; HFX preamp{}; BASS_CHANNELINFO info{};
		if (target && enabled)
		{
			const double reserve = automaticHeadroom ? bae_eq::MaxPositiveGainDb(filters, count) : 0.0;
			const double effective = (std::min)(preampDb, -reserve);
			if (effective < -0.0001)
			{
				#ifdef BASSAUDIOENGINE_TEST
				if (g_testFailEqualizerFxAfter == 0) return false;
				if (g_testFailEqualizerFxAfter > 0) --g_testFailEqualizerFxAfter;
				#endif
				preamp = BASS_ChannelSetFX(target, BASS_FX_BFX_VOLUME, 10); if (!preamp) goto failed;
				BASS_BFX_VOLUME v{}; v.lChannel = 0; v.fVolume = static_cast<float>(std::pow(10.0, effective / 20.0));
				#ifdef BASSAUDIOENGINE_TEST
				if (g_testFailEqualizerParametersAfter == 0) goto failed;
				if (g_testFailEqualizerParametersAfter > 0) --g_testFailEqualizerParametersAfter;
				#endif
				if (!BASS_FXSetParameters(preamp, &v)) goto failed;
			}
			if (!BASS_ChannelGetInfo(target, &info)) goto failed;
			for (size_t i = 0; i < count; ++i)
			{
				const auto &f = filters[i]; if (std::abs(f.gainDb) < 0.1) continue;
				#ifdef BASSAUDIOENGINE_TEST
				if (g_testFailEqualizerFxAfter == 0) goto failed;
				if (g_testFailEqualizerFxAfter > 0) --g_testFailEqualizerFxAfter;
				#endif
				candidate[i] = BASS_ChannelSetFX(target, BASS_FX_BFX_BQF, 0); if (!candidate[i]) goto failed;
				BASS_BFX_BQF p{}; p.lFilter = f.type == BaeEqFilterType::LowShelf ? BASS_BFX_BQF_LOWSHELF : f.type == BaeEqFilterType::HighShelf ? BASS_BFX_BQF_HIGHSHELF : BASS_BFX_BQF_PEAKINGEQ;
				p.fCenter = static_cast<float>(f.frequencyHz); p.fGain = static_cast<float>(f.gainDb);
				p.fBandwidth = f.type == BaeEqFilterType::Peaking ? static_cast<float>(bae_eq::BandwidthOctaves(f.q, f.frequencyHz, info.freq)) : 0.0F;
				p.fQ = 0.0F; p.fS = f.type == BaeEqFilterType::Peaking ? 0.0F : static_cast<float>(f.shelfSlope); p.lChannel = BASS_BFX_CHANALL;
				#ifdef BASSAUDIOENGINE_TEST
				if (g_testFailEqualizerParametersAfter == 0) goto failed;
				if (g_testFailEqualizerParametersAfter > 0) --g_testFailEqualizerParametersAfter;
				#endif
				if (!BASS_FXSetParameters(candidate[i], &p)) goto failed;
			}
		}
		// The caller must ensure output is stopped. Packaged BASS_FX rejects
		// initially bypassed BQF effects; preparing these on a live target would
		// temporarily cascade old and new EQ. No audio callback is locked here.
		if (g_engine.eqOwner) { if (g_engine.eqPreampHandle) BASS_ChannelRemoveFX(g_engine.eqOwner, g_engine.eqPreampHandle); for (HFX h : g_engine.eqHandles) if (h) BASS_ChannelRemoveFX(g_engine.eqOwner, h); }
		g_engine.eqOwner = target; g_engine.eqPreampHandle = preamp; g_engine.eqHandles = candidate; return true;
	failed:
		if (target) { if (preamp) BASS_ChannelRemoveFX(target, preamp); for (HFX h : candidate) if (h) BASS_ChannelRemoveFX(target, h); }
		return false;
	}

void ApplyEqualizerUnsafe()
	{
		const HSTREAM target = (g_engine.mixerHandle != 0)
			? g_engine.mixerHandle
			: g_engine.activeHandle;

		RemoveEqualizerUnsafe();

		if (target == 0)
		{
			return;
		}

		g_engine.eqOwner = target;
		if (g_engine.eqEnabled)
		{
			const double reserve = g_engine.eqAutoHeadroom
				? bae_eq::MaxPositiveGainDb(g_engine.eqFilters.data(), g_engine.eqFilterCount)
				: 0.0;
			const double preampDb = (std::min)(g_engine.eqPreampDb, -reserve);
			if (preampDb < -0.0001)
			{
				g_engine.eqPreampHandle = BASS_ChannelSetFX(target, BASS_FX_BFX_VOLUME, 10);
				if (g_engine.eqPreampHandle != 0)
				{
					BASS_BFX_VOLUME level{};
					level.lChannel = 0;
					level.fVolume = static_cast<float>(std::pow(10.0, preampDb / 20.0));
					BASS_FXSetParameters(g_engine.eqPreampHandle, &level);
				}
			}
			BASS_CHANNELINFO info{};
			const double sampleRate = BASS_ChannelGetInfo(target, &info) ? info.freq : 0.0;
			for (size_t i = 0; i < g_engine.eqFilterCount; ++i)
			{
				const auto &filter = g_engine.eqFilters[i];
				if (std::abs(filter.gainDb) < 0.1 || !bae_eq::Validate(filter, sampleRate)) continue;
				const HFX fx = BASS_ChannelSetFX(target, BASS_FX_BFX_BQF, 0);
				if (fx == 0) continue;
				BASS_BFX_BQF parameter{};
				parameter.lFilter = BASS_BFX_BQF_PEAKINGEQ;
				if (filter.type == BaeEqFilterType::LowShelf) parameter.lFilter = BASS_BFX_BQF_LOWSHELF;
				else if (filter.type == BaeEqFilterType::HighShelf) parameter.lFilter = BASS_BFX_BQF_HIGHSHELF;
				parameter.fCenter = static_cast<float>(filter.frequencyHz);
				parameter.fGain = static_cast<float>(filter.gainDb);
				const bool isPeaking = filter.type == BaeEqFilterType::Peaking;
				const bool useLegacyQ = isPeaking && g_engine.eqUsesLegacyBqfQ;
				parameter.fBandwidth = isPeaking && !useLegacyQ
					? static_cast<float>(bae_eq::BandwidthOctaves(filter.q, filter.frequencyHz, sampleRate)) : 0.0F;
				// BASS requires fQ=0 when fBandwidth or shelf slope is in use.
				parameter.fQ = useLegacyQ ? 0.7F : 0.0F;
				parameter.fS = filter.type == BaeEqFilterType::Peaking ? 0.0F : static_cast<float>(filter.shelfSlope);
				parameter.lChannel = BASS_BFX_CHANALL;
				if (BASS_FXSetParameters(fx, &parameter)) g_engine.eqHandles[i] = fx;
				else BASS_ChannelRemoveFX(target, fx);
			}
		}
		if (g_engine.reverbWetMix > 0.001)
		{
			g_engine.reverbHandle = BASS_ChannelSetFX(target, BASS_FX_BFX_FREEVERB, 1);
			if (g_engine.reverbHandle != 0)
			{
				BASS_BFX_FREEVERB parameters{};
				// Keep dry + wet bounded instead of adding wet gain on top of unity.
				parameters.fDryMix = static_cast<float>(1.0 / (1.0 + g_engine.reverbWetMix));
				parameters.fWetMix = static_cast<float>(g_engine.reverbWetMix / (1.0 + g_engine.reverbWetMix));
				parameters.fRoomSize = 0.55F;
				parameters.fDamp = 0.55F;
				parameters.fWidth = 0.8F;
				parameters.lChannel = BASS_BFX_CHANALL;
				if (!BASS_FXSetParameters(g_engine.reverbHandle, &parameters))
				{
					BASS_ChannelRemoveFX(target, g_engine.reverbHandle);
					g_engine.reverbHandle = 0;
				}
			}
		}
	}

	// -----------------------------------------------------------------
	// Initialize WASAPI exclusive output with the mixer pipeline
	// -----------------------------------------------------------------

	[[nodiscard]] bool InitWasapiExclusive()
	{
		if (g_engine.activeHandle == 0) [[unlikely]]
		{
			return false;
		}

		// Get source format info from the tempo stream
		BASS_CHANNELINFO channelInfo{};
		if (!BASS_ChannelGetInfo(g_engine.activeHandle, &channelInfo)) [[unlikely]]
		{
			return false;
		}

		// Negotiate a format the device actually supports in exclusive mode
		const DeviceFormat deviceFmt = NegotiateExclusiveFormat(channelInfo.freq, channelInfo.chans);

		// Create a BASSmix mixer stream at the device's native format.
		// The mixer runs in decode mode so WASAPI pulls from it.
		// BASS_MIXER_NONSTOP keeps the mixer running even when the source temporarily has no data (prevents glitches during seeks).
		constexpr DWORD mixerFlags = BASS_STREAM_DECODE | BASS_SAMPLE_FLOAT | BASS_MIXER_NONSTOP | BASS_MIXER_QUEUE;
		g_engine.mixerHandle = BASS_Mixer_StreamCreate(deviceFmt.freq, deviceFmt.chans, mixerFlags);
		if (g_engine.mixerHandle == 0) [[unlikely]]
		{
			return false;
		}

		// Add the tempo stream as a source into the mixer.
		// BASSmix will automatically resample from the source rate to the mixer rate, which eliminates the pitch/speed problems.
		constexpr DWORD addFlags = BASS_MIXER_CHAN_NORAMPIN | BASS_MIXER_CHAN_BUFFER;
		if (!BASS_Mixer_StreamAddChannel(g_engine.mixerHandle, g_engine.activeHandle, addFlags)) [[unlikely]]
		{
			BASS_StreamFree(g_engine.mixerHandle);
			g_engine.mixerHandle = 0;
			return false;
		}

		// Set syncs on the source channel through the mixer
		BASS_ChannelSetSync(g_engine.mixerHandle, BASS_SYNC_MIXER_QUEUE | BASS_SYNC_MIXTIME, 0, OnMixerQueueSync, nullptr);
		BASS_Mixer_ChannelSetSync(g_engine.activeHandle, BASS_SYNC_END | BASS_SYNC_MIXTIME, 0, OnPlaybackEndedSync, nullptr);
		BASS_Mixer_ChannelSetSync(g_engine.activeHandle, BASS_SYNC_STALL, 0, OnStallSync, nullptr);

		// Initialize WASAPI in exclusive mode — NO BASS_WASAPI_AUTOFORMAT.
		// We've already negotiated a supported format, and BASSmix handles all the resampling, so WASAPI doesn't need to convert anything.
		constexpr DWORD wasapiFlags = BASS_WASAPI_EXCLUSIVE;
		if (!BASS_WASAPI_Init(-1, deviceFmt.freq, deviceFmt.chans, wasapiFlags, 0.1F, 0, WasapiProc, nullptr)) [[unlikely]]
		{
			BASS_Mixer_ChannelRemove(g_engine.activeHandle);
			BASS_StreamFree(g_engine.mixerHandle);
			g_engine.mixerHandle = 0;
			return false;
		}

		g_engine.wasapiInitialized = true;
		g_engine.exclusiveMode = true;

		// Apply saved volume via DSP volume on the mixer
		ApplyVolumeUnsafe(g_engine.currentVolume);

		// 输出换成了 mixer 流，把均衡器挂到新流上
		ApplyEqualizerUnsafe();

		return true;
	}
}

// =====================================================================
// Exported API
// =====================================================================

void WINAPI BaeSetCallbacks(BassAudioEngineCallback playbackEndedCallback, BassAudioEngineCallback playbackFailedCallback)
{
	const std::lock_guard lock{g_engineMutex};
	g_engine.playbackEndedCallback = playbackEndedCallback;
	g_engine.playbackFailedCallback = playbackFailedCallback;
}

BOOL WINAPI BaeInitialize()
{
	const std::lock_guard lifecycleLock{g_lifecycleMutex};
	const std::lock_guard lock{g_engineMutex};
	g_shuttingDown.store(false, std::memory_order_release);
	return EnsureBassInitialized() ? TRUE : FALSE;
}

void WINAPI BaeShutdown()
{
	const std::lock_guard lifecycleLock{g_lifecycleMutex};
	{
		const std::lock_guard workersLock{g_stallWorkersMutex};
		g_shuttingDown.store(true, std::memory_order_release);
	}
	{
		const std::lock_guard lock{g_engineMutex};

		FreeStreamsUnsafe();

		if (g_engine.bassInitialized) [[likely]]
		{
			BASS_Free();
			g_engine.bassInitialized = false;
		}

		g_engine.playbackEndedCallback = nullptr;
		g_engine.playbackFailedCallback = nullptr;
	}
	// Workers may be waiting to acquire g_engineMutex; never wait while holding it.
	// Also drain callbacks which copied a delegate before SetCallbacks cleared it.
	std::unique_lock workersLock{g_stallWorkersMutex};
	g_stallWorkersFinished.wait(workersLock, [] { return g_stallWorkers == 0 && g_nativeCallbacks == 0; });
}

BOOL WINAPI BaeLoadSong(const wchar_t *path, BOOL isOnline, BOOL isExclusiveMode, double volume, double speed, double *totalSeconds)
{
	const std::lock_guard lock{g_engineMutex};

	FreeStreamsUnsafe();

	if (!EnsureBassInitialized()) [[unlikely]]
	{
		return FALSE;
	}

	const bool useTempo = std::abs(speed - 1.0) > 0.001 || std::abs(g_engine.pitchSemitones) > 0.001;
	// Both output modes feed a persistent mixer so gapless preloads share one render timeline.
	const bool decodeOnly = true;
	g_engine.mainHandle = CreateMainStream(path, isOnline, decodeOnly);
	if (g_engine.mainHandle == 0 && BASS_ErrorGetCode() == BASS_ERROR_INIT) [[unlikely]]
	{
		g_engine.bassInitialized = false;
		if (!EnsureBassInitialized()) [[unlikely]]
		{
			return FALSE;
		}

		g_engine.mainHandle = CreateMainStream(path, isOnline, decodeOnly);
	}

	if (g_engine.mainHandle == 0) [[unlikely]]
	{
		return FALSE;
	}

	// In exclusive mode, the tempo stream must be in decode mode so it can be fed into the BASSmix mixer.
	// FREESOURCE transfers source lifetime to tempo in both modes.
	if (useTempo)
	{
		const DWORD tempoFlags = BASS_FX_FREESOURCE | BASS_STREAM_DECODE;
		g_engine.fxHandle = BASS_FX_TempoCreate(g_engine.mainHandle, tempoFlags);
		if (g_engine.fxHandle == 0) [[unlikely]]
		{
			BASS_StreamFree(g_engine.mainHandle);
			g_engine.mainHandle = 0;
			return FALSE;
		}
		BASS_ChannelSetAttribute(g_engine.fxHandle, BASS_ATTRIB_TEMPO, static_cast<float>((speed - 1.0) * 100.0));
		BASS_ChannelSetAttribute(g_engine.fxHandle, BASS_ATTRIB_TEMPO_PITCH, static_cast<float>(g_engine.pitchSemitones));
	}
	g_engine.activeHandle = useTempo ? g_engine.fxHandle : g_engine.mainHandle;
	AttachNormalizationUnsafe();
	g_engine.exclusiveMode = isExclusiveMode ? true : false;

	// Save the requested volume; it will be applied when the pipeline is fully constructed (in BaePlay for exclusive, or here for shared).
	g_engine.currentVolume = static_cast<float>(volume);

	if (!isExclusiveMode)
	{
		BASS_CHANNELINFO sourceInfo{};
		if (!BASS_ChannelGetInfo(g_engine.activeHandle, &sourceInfo)) { FreeStreamsUnsafe(); return FALSE; }
		g_engine.mixerHandle = BASS_Mixer_StreamCreate(sourceInfo.freq, sourceInfo.chans, BASS_SAMPLE_FLOAT | BASS_MIXER_QUEUE);
		if (!g_engine.mixerHandle || !BASS_Mixer_StreamAddChannel(g_engine.mixerHandle, g_engine.activeHandle, BASS_MIXER_CHAN_NORAMPIN | BASS_MIXER_CHAN_BUFFER)) { FreeStreamsUnsafe(); return FALSE; }
		BASS_ChannelSetSync(g_engine.mixerHandle, BASS_SYNC_MIXER_QUEUE | BASS_SYNC_MIXTIME, 0, OnMixerQueueSync, nullptr);
		BASS_Mixer_ChannelSetSync(g_engine.activeHandle, BASS_SYNC_END | BASS_SYNC_MIXTIME, 0, OnPlaybackEndedSync, nullptr);
		BASS_Mixer_ChannelSetSync(g_engine.activeHandle, BASS_SYNC_STALL, 0, OnStallSync, nullptr);
		BASS_ChannelSetAttribute(g_engine.mixerHandle, BASS_ATTRIB_VOL, g_engine.currentVolume);
	}

	if (totalSeconds != nullptr) [[likely]]
	{
		const QWORD lengthBytes = BASS_ChannelGetLength(g_engine.activeHandle, BASS_POS_BYTE);
		*totalSeconds = BASS_ChannelBytes2Seconds(g_engine.activeHandle, lengthBytes);
	}

	// 新流建好后把均衡器接回去（开关和增益都存在引擎里，换歌不需要外面再通知）
	ApplyEqualizerUnsafe();

	return TRUE;
}

void WINAPI BaeStop()
{
	const std::lock_guard lock{g_engineMutex};
	FreeStreamsUnsafe();
}

BOOL WINAPI BaePlay(BOOL isExclusiveMode)
{
	const std::lock_guard lock{g_engineMutex};

	if (g_engine.activeHandle == 0) [[unlikely]]
	{
		return FALSE;
	}

	if (isExclusiveMode)
	{
		// If WASAPI is already running, nothing to do
		if (BASS_WASAPI_IsStarted()) [[unlikely]]
		{
			return TRUE;
		}

		// If WASAPI was initialized (paused state), just restart it
		if (g_engine.wasapiInitialized)
		{
			return BASS_WASAPI_Start() ? TRUE : FALSE;
		}

		// First-time setup: build the full mixer pipeline and init WASAPI
		if (!InitWasapiExclusive()) [[unlikely]]
		{
			return FALSE;
		}

		return BASS_WASAPI_Start() ? TRUE : FALSE;
	}

	// Shared mode playback
	if (BASS_ChannelIsActive(g_engine.mixerHandle) == BASS_ACTIVE_PLAYING) [[unlikely]]
	{
		return TRUE;
	}

	if (BASS_ChannelPlay(g_engine.mixerHandle, FALSE)) [[likely]]
	{
		return TRUE;
	}

	if (BASS_ErrorGetCode() == BASS_ERROR_START && BASS_Start())
	{
		return BASS_ChannelPlay(g_engine.mixerHandle, FALSE) ? TRUE : FALSE;
	}

	return FALSE;
}

void WINAPI BaePause(BOOL isExclusiveMode)
{
	const std::lock_guard lock{g_engineMutex};

	if (g_engine.activeHandle == 0) [[unlikely]]
	{
		return;
	}

	if (isExclusiveMode)
	{
		if (BASS_WASAPI_IsStarted()) [[likely]]
		{
			BASS_WASAPI_Stop(FALSE);
		}

		return;
	}

	BASS_ChannelPause(g_engine.mixerHandle);
}

void WINAPI BaeSetSpeed(double speed)
{
	const std::lock_guard lock{g_engineMutex};

	if (g_engine.activeHandle == 0) [[unlikely]]
	{
		return;
	}

	const float tempoPercent = static_cast<float>((speed - 1.0) * 100.0);
	if (g_engine.fxHandle != 0)
	{
		BASS_ChannelSetAttribute(g_engine.fxHandle, BASS_ATTRIB_TEMPO, tempoPercent);
	}
	else if (std::abs(speed - 1.0) > 0.001)
	{
		// A bypassed stream can only become a tempo stream while stopped; caller reloads on topology changes.
		return;
	}
}

void WINAPI BaeSetPitch(double semitones)
{
	const std::lock_guard lock{g_engineMutex};
	g_engine.pitchSemitones = std::isfinite(semitones) ? (std::max)(-12.0, (std::min)(12.0, semitones)) : 0.0;
	if (g_engine.fxHandle != 0)
		BASS_ChannelSetAttribute(g_engine.fxHandle, BASS_ATTRIB_TEMPO_PITCH, static_cast<float>(g_engine.pitchSemitones));
}

void WINAPI BaeSetVolume(double volume)
{
	const std::lock_guard lock{g_engineMutex};
	ApplyVolumeUnsafe(static_cast<float>(volume));
}

double WINAPI BaeGetPositionSeconds()
{
	const std::lock_guard lock{g_engineMutex};

	if (g_engine.activeHandle == 0) [[unlikely]]
	{
		return -1.0;
	}

	if (g_engine.mixerHandle != 0)
	{
		// When using a mixer, get the position of the source channel through the mixer for accurate timing
		const QWORD positionBytes = BASS_Mixer_ChannelGetPosition(g_engine.activeHandle, BASS_POS_BYTE);
		return BASS_ChannelBytes2Seconds(g_engine.activeHandle, positionBytes);
	}

	const QWORD positionBytes = BASS_ChannelGetPosition(g_engine.activeHandle, BASS_POS_BYTE);
	return BASS_ChannelBytes2Seconds(g_engine.activeHandle, positionBytes);
}

BOOL WINAPI BaeSetPositionSeconds(double targetSeconds)
{
	const std::lock_guard lock{g_engineMutex};

	if (g_engine.activeHandle == 0) [[unlikely]]
	{
		return FALSE;
	}

	const QWORD targetBytes = BASS_ChannelSeconds2Bytes(g_engine.activeHandle, targetSeconds);

	BOOL result{};
	if (g_engine.mixerHandle != 0)
	{
		// Seek through the mixer for proper buffer management
		result = BASS_Mixer_ChannelSetPosition(g_engine.activeHandle, targetBytes, BASS_POS_BYTE | BASS_POS_MIXER_RESET);
	}
	else
	{
		result = BASS_ChannelSetPosition(g_engine.activeHandle, targetBytes, BASS_POS_BYTE);
	}

	if (!result && BASS_ErrorGetCode() == BASS_ERROR_POSITION) [[unlikely]]
	{
		for (int retryCount = 0; retryCount < 5 && !result; ++retryCount)
		{
			std::this_thread::sleep_for(std::chrono::milliseconds{200});

			if (g_engine.mixerHandle != 0)
			{
				result = BASS_Mixer_ChannelSetPosition(g_engine.activeHandle, targetBytes, BASS_POS_BYTE | BASS_POS_MIXER_RESET);
			}
			else
			{
				result = BASS_ChannelSetPosition(g_engine.activeHandle, targetBytes, BASS_POS_BYTE);
			}
		}
	}

	return result ? TRUE : FALSE;
}

int WINAPI BaeGetLastError()
{
	return BASS_ErrorGetCode();
}

BOOL WINAPI BaeGetOutputInfo(wchar_t *text, DWORD capacity)
{
	if (text == nullptr || capacity == 0) return FALSE;
	const std::lock_guard lock{g_engineMutex};
	text[0] = L'\0';
	if (g_engine.activeHandle == 0) return FALSE;
	const auto utf8 = [](const char *value) -> std::wstring
	{
		if (value == nullptr) return {};
		const int count = MultiByteToWideChar(CP_ACP, 0, value, -1, nullptr, 0);
		if (count < 1) return {};
		std::wstring result(static_cast<size_t>(count), L'\0');
		MultiByteToWideChar(CP_ACP, 0, value, -1, result.data(), count);
		result.pop_back();
		return result;
	};
	std::wstring deviceName;
	DWORD rate{}, channels{}, bits{};
	bool floating{};
	bool formatKnown{};
	if (g_engine.wasapiInitialized)
	{
		BASS_WASAPI_DEVICEINFO device{};
		BASS_WASAPI_INFO info{};
		if (BASS_WASAPI_GetDeviceInfo(BASS_WASAPI_GetDevice(), &device)) deviceName = utf8(device.name);
		if (BASS_WASAPI_GetInfo(&info))
		{
			rate = info.freq; channels = info.chans;
			floating = info.format == BASS_WASAPI_FORMAT_FLOAT;
			constexpr DWORD depths[] = {32, 8, 16, 24, 32};
			if (info.format < std::size(depths)) { bits = depths[info.format]; formatKnown = true; }
		}
	}
	else
	{
		// Shared mode uses the Windows default render endpoint. Query its actual mix format,
		// rather than mistaking BASS's initialized frequency or source float for output format.
		const HRESULT initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		IMMDeviceEnumerator *enumerator{};
		IMMDevice *endpoint{};
		if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator))))
		{
			if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eMultimedia, &endpoint)))
			{
				IPropertyStore *properties{}; PROPVARIANT name{};
				if (SUCCEEDED(endpoint->OpenPropertyStore(STGM_READ, &properties)))
				{
					if (SUCCEEDED(properties->GetValue(PKEY_Device_FriendlyName, &name)) && name.vt == VT_LPWSTR) deviceName = name.pwszVal;
					PropVariantClear(&name); properties->Release();
				}
			}
			if (endpoint != nullptr)
			{
				IAudioClient *client{};
				if (SUCCEEDED(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, reinterpret_cast<void **>(&client))))
				{
					WAVEFORMATEX *format{};
					if (SUCCEEDED(client->GetMixFormat(&format)))
					{
						rate = format->nSamplesPerSec; channels = format->nChannels; bits = format->wBitsPerSample;
						floating = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
						if (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE && format->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX))
							floating = reinterpret_cast<WAVEFORMATEXTENSIBLE *>(format)->SubFormat.Data1 == WAVE_FORMAT_IEEE_FLOAT;
						formatKnown = true; CoTaskMemFree(format);
					}
					client->Release();
				}
				endpoint->Release();
			}
			enumerator->Release();
		}
		if (SUCCEEDED(initialized)) CoUninitialize();
	}
	const std::wstring result = L"device=" + deviceName + L"; rate=" + std::to_wstring(rate)
		+ L"; channels=" + std::to_wstring(channels) + L"; output="
		+ (formatKnown ? std::to_wstring(bits) + (floating ? L"-bit float" : L"-bit PCM") : L"unknown")
		+ L"; mode=" + (g_engine.wasapiInitialized ? L"exclusive" : L"shared")
		+ L"; tempo=" + (g_engine.fxHandle == 0 ? L"bypass" : L"active")
		+ L"; formatSource=" + (g_engine.wasapiInitialized ? L"BASS_WASAPI_GetInfo" : L"IAudioClient.GetMixFormat");
	if (result.size() + 1 > capacity) return FALSE;
	wcscpy_s(text, capacity, result.c_str());
	return TRUE;
}

BOOL WINAPI BaeIsLastErrorBusy()
{
	return BASS_ErrorGetCode() == BASS_ERROR_BUSY ? TRUE : FALSE;
}

void WINAPI BaeSetEqualizer(BOOL isOn, double band1, double band2, double band3, double band4, double band5)
{
	BaeSetEqualizerEx(isOn, band1, band2, band3, band4, band5, 0, FALSE);
}

void WINAPI BaeSetEqualizerEx(BOOL isOn, double band1, double band2, double band3, double band4, double band5, double preampDb, BOOL automaticHeadroom)
{
	BaeSetEqualizer10Ex(isOn, band1, band1, band2, band2, (band2 + band3) / 2,
		band3, (band3 + band4) / 2, band4, band5, band5, preampDb, automaticHeadroom);
}

void WINAPI BaeSetEqualizer10Ex(BOOL isOn, double band1, double band2, double band3, double band4, double band5, double band6, double band7, double band8, double band9, double band10, double preampDb, BOOL automaticHeadroom)
{
	const std::lock_guard lock{g_engineMutex};

	g_engine.eqEnabled = isOn ? true : false;
	g_engine.eqGains = {
		static_cast<float>(band1),
		static_cast<float>(band2),
		static_cast<float>(band3),
		static_cast<float>(band4),
		static_cast<float>(band5),
		static_cast<float>(band6),
		static_cast<float>(band7),
		static_cast<float>(band8),
		static_cast<float>(band9),
		static_cast<float>(band10),
	};
	for (float &gain : g_engine.eqGains)
		gain = std::isfinite(gain) ? (std::max)(-12.0F, (std::min)(12.0F, gain)) : 0.0F;
	g_engine.eqFilterCount = g_engine.eqFilters.size();
	g_engine.eqUsesLegacyBqfQ = true;
	for (size_t i = 0; i < g_engine.eqFilterCount; ++i)
		g_engine.eqFilters[i] = { BaeEqFilterType::Peaking, _eqCenters[i], g_engine.eqGains[i], 0.7, 1.0 };
	g_engine.eqPreampDb = std::isfinite(preampDb) ? (std::max)(-24.0, (std::min)(0.0, preampDb)) : 0.0;
	g_engine.eqAutoHeadroom = automaticHeadroom != FALSE;

	ApplyEqualizerUnsafe();
}

BOOL WINAPI BaeSetParametricEqualizer(BOOL isOn, const BaeEqFilter *filters, DWORD count, double preampDb, BOOL automaticHeadroom)
{
	if (count > bae_eq::MaxFilters || (count != 0 && filters == nullptr)) return FALSE;
	const std::lock_guard lock{g_engineMutex};
	const HSTREAM target = g_engine.mixerHandle != 0 ? g_engine.mixerHandle : g_engine.activeHandle;
	// Reject live application until BASS multi-effect switching can be made
	// reliable without blocking the WASAPI pull callback. FALSE preserves state.
	if (g_engine.wasapiInitialized && BASS_WASAPI_IsStarted()) return FALSE;
	BASS_CHANNELINFO info{};
	double sampleRate = 48000.0;
	if (target != 0)
	{
		if (!BASS_ChannelGetInfo(target, &info)) return FALSE;
		sampleRate = info.freq;
		// Decode channels report PLAYING while data remains, even when no output
		// is pulling them. WASAPI activity is checked separately above.
		const DWORD activity = BASS_ChannelIsActive(target);
		if (!(info.flags & BASS_STREAM_DECODE) &&
			(activity == BASS_ACTIVE_PLAYING || activity == BASS_ACTIVE_STALLED)) return FALSE;
	}
	for (DWORD i = 0; i < count; ++i)
		if (!bae_eq::Validate(filters[i], sampleRate)) return FALSE;
	if (!std::isfinite(preampDb) || preampDb < -24.0 || preampDb > 0.0) return FALSE;
	const bool enabled = isOn != FALSE;
	const bool autoHeadroom = automaticHeadroom != FALSE;
	if (!TryInstallParametricEqualizerUnsafe(target, filters, count, enabled, preampDb, autoHeadroom)) return FALSE;
	g_engine.eqFilterCount = count;
	if (count) std::copy_n(filters, count, g_engine.eqFilters.begin());
	g_engine.eqUsesLegacyBqfQ = false;
	g_engine.eqEnabled = enabled;
	g_engine.eqGains.fill(0.0F);
	g_engine.eqPreampDb = preampDb;
	g_engine.eqAutoHeadroom = autoHeadroom;
	return TRUE;
}

BOOL WINAPI BaeGetEqualizerResponse(const BaeEqFilter *filters, DWORD count, double sampleRate, const double *frequenciesHz, double *responseDb, DWORD frequencyCount)
{
	if (count > bae_eq::MaxFilters || (count != 0 && filters == nullptr) ||
		(frequencyCount != 0 && (!frequenciesHz || !responseDb)) || !std::isfinite(sampleRate) || sampleRate <= 0.0) return FALSE;
	for (DWORD i = 0; i < count; ++i) if (!bae_eq::Validate(filters[i], sampleRate)) return FALSE;
	for (DWORD i = 0; i < frequencyCount; ++i)
		if (!std::isfinite(frequenciesHz[i]) || frequenciesHz[i] <= 0.0 || frequenciesHz[i] >= sampleRate * 0.5) return FALSE;
	for (DWORD i = 0; i < frequencyCount; ++i)
		responseDb[i] = bae_eq::ResponseDb(filters, count, sampleRate, frequenciesHz[i]);
	return TRUE;
}

BOOL WINAPI BaeEstimateEqualizerPeak(const BaeEqFilter *filters, DWORD count, double sampleRate, double sourcePeakDbfs, double preampDb, BOOL automaticHeadroom, double *estimatedPeakDbfs)
{
	if (!estimatedPeakDbfs || count > bae_eq::MaxFilters || (count != 0 && filters == nullptr) ||
		!std::isfinite(sampleRate) || sampleRate <= 0.0 || !std::isfinite(sourcePeakDbfs) ||
	sourcePeakDbfs < -120.0 || sourcePeakDbfs > 24.0) return FALSE;
	for (DWORD i = 0; i < count; ++i) if (!bae_eq::Validate(filters[i], sampleRate)) return FALSE;
	const double manual = std::isfinite(preampDb) ? (std::max)(-24.0, (std::min)(0.0, preampDb)) : 0.0;
	const double maximumBoost = bae_eq::MaxPositiveGainDb(filters, count);
	const double reserve = automaticHeadroom ? maximumBoost : 0.0;
	const double effectivePreamp = (std::min)(manual, -reserve);
	*estimatedPeakDbfs = sourcePeakDbfs + maximumBoost + effectivePreamp;
	return TRUE;
}

void WINAPI BaeSetSoundField(double wetMix)
{
	const std::lock_guard lock{g_engineMutex};
	g_engine.reverbWetMix = std::isfinite(wetMix) ? (std::max)(0.0, (std::min)(0.6, wetMix)) : 0.0;
	ApplyEqualizerUnsafe();
}

void WINAPI BaeSetPreloadGeneration(long long id)
{
 const std::lock_guard lock{g_engineMutex};
 FreePendingUnsafe(); g_desiredPreload = id;
}
BOOL WINAPI BaePreloadSong(const wchar_t *path, BOOL online, BOOL exclusive, double volume, double speed, long long id, double gapSeconds, double gainDb, double *duration)
{
 double pitchSemitones{};
 { const std::lock_guard lock{g_engineMutex};
   if (!path || id == 0 || g_desiredPreload != id || !g_engine.activeHandle || g_engine.exclusiveMode != !!exclusive) return FALSE;
   pitchSemitones = g_engine.pitchSemitones;
 }
 PendingState ready{};
 if (!BuildStreamSetUnsafe(path, online, exclusive, speed, pitchSemitones, ready.mainHandle, ready.fxHandle, ready.activeHandle, ready.totalSeconds)) return FALSE;
 ready.exclusiveMode = !!exclusive; ready.transitionId=id; ready.gapSeconds=(std::max)(0.0,(std::min)(2.0,gapSeconds));
 const std::lock_guard lock{g_engineMutex};
 if (g_desiredPreload != id || g_engine.exclusiveMode != !!exclusive || !g_engine.activeHandle)
 { BASS_StreamFree(ready.fxHandle ? ready.fxHandle : ready.mainHandle); return FALSE; }
 FreePendingUnsafe();
 ready.normalizationDb = std::isfinite(gainDb) ? (std::max)(-60.0, (std::min)(24.0, gainDb)) : 0;
 ready.normalization = AttachNormalizationForUnsafe(ready.activeHandle, ready.normalizationDb);
 g_pending = std::move(ready);
 BASS_ChannelSetAttribute(ready.activeHandle, BASS_ATTRIB_VOL, 1.0F);
 g_pendingExclusive = !!exclusive; g_pendingActive.store(ready.activeHandle, std::memory_order_release);
 if (!g_engine.mixerHandle || !BASS_Mixer_StreamAddChannelEx(g_engine.mixerHandle,ready.activeHandle,BASS_MIXER_CHAN_NORAMPIN|BASS_MIXER_CHAN_BUFFER,BASS_ChannelSeconds2Bytes(g_engine.mixerHandle,ready.gapSeconds),0))
 { FreePendingUnsafe(); return FALSE; }
 BASS_Mixer_ChannelSetSync(ready.activeHandle,BASS_SYNC_END|BASS_SYNC_MIXTIME,0,OnPlaybackEndedSync,nullptr);
 BASS_Mixer_ChannelSetSync(ready.activeHandle,BASS_SYNC_STALL,0,OnStallSync,nullptr);
 if(duration) *duration=ready.totalSeconds;
 return TRUE;
}
BOOL WINAPI BaeConsumePreloadedTransition(long long *id, double *duration, double *gapMs)
{
 const std::lock_guard lock{g_engineMutex};
 const auto completed=g_transitionReady.exchange(0);
 if(!completed || completed != g_pending.transitionId || completed != g_desiredPreload) return FALSE;
 const auto previous=g_engine.fxHandle ? g_engine.fxHandle : g_engine.mainHandle;
 DetachNormalizationUnsafe();
 g_engine.mainHandle=g_pending.mainHandle; g_engine.fxHandle=g_pending.fxHandle; g_engine.activeHandle=g_pending.activeHandle;
 if(id) *id=completed; if(duration) *duration=g_pending.totalSeconds; if(gapMs) *gapMs=g_pending.gapSeconds*1000.0;
 g_normalizationDb=g_pending.normalizationDb; g_normalization=std::move(g_pending.normalization);
 g_pendingActive=0; g_desiredPreload=0; g_pending={};
 if(previous) BASS_StreamFree(previous);
 ApplyEqualizerUnsafe();
 return TRUE;
}
BOOL WINAPI BaeCancelPreload()
{
 const std::lock_guard lock{g_engineMutex};
 const auto id = g_desiredPreload.load(std::memory_order_acquire);
 if (id != 0 && g_transitionReady.load(std::memory_order_acquire) == id) return TRUE;
 g_desiredPreload.store(0, std::memory_order_release);
 FreePendingUnsafe();
 return FALSE;
}
void WINAPI BaeSetNormalizationGain(double gainDb)
{
 const std::lock_guard lock{g_engineMutex};
 g_normalizationDb = std::isfinite(gainDb) ? (std::max)(-60.0, (std::min)(24.0, gainDb)) : 0.0;
 if (g_normalization) g_normalization->target.store(std::pow(10.0, g_normalizationDb / 20.0), std::memory_order_relaxed);
 else g_normalization = AttachNormalizationForUnsafe(g_engine.activeHandle, g_normalizationDb, true);
}
