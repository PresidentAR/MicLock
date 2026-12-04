#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <mmreg.h>
#include <mmdeviceapi.h>
#include <audioapotypes.h>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <new>

namespace {

constexpr CLSID CLSID_MicLockBoostApo = {
    0xB6E3A41F, 0x9D2C, 0x4E8B, {0x8C, 0x71, 0x5A, 0x3F, 0x19, 0xD2, 0xE4, 0x01}
};
constexpr IID IID_IAudioProcessingObject = {
    0xFD7F2B29, 0x24D0, 0x4B5C, {0xB1, 0x77, 0x59, 0x2C, 0x39, 0xF9, 0xCA, 0x10}
};
constexpr IID IID_IAudioProcessingObjectConfiguration = {
    0x0E5ED805, 0xABA6, 0x49C3, {0x8F, 0x9A, 0x2B, 0x8C, 0x88, 0x9C, 0x4F, 0xA8}
};
constexpr IID IID_IAudioProcessingObjectRT = {
    0x9E1D6A6D, 0xDDBC, 0x4E95, {0xA4, 0xC7, 0xAD, 0x64, 0xBA, 0x37, 0x84, 0x6C}
};
constexpr IID IID_IAudioSystemEffects = {
    0x5FA00F27, 0xADD6, 0x499A, {0x8A, 0x9D, 0x6B, 0x98, 0x52, 0x1F, 0xA7, 0x5B}
};
constexpr IID IID_IAudioSystemEffects2 = {
    0xBAFE99D2, 0x7436, 0x44CE, {0x9E, 0x0E, 0x4D, 0x89, 0xAF, 0xBF, 0xFF, 0x56}
};
constexpr IID IID_IAudioMediaType = {
    0x4E997F73, 0xB71F, 0x4798, {0x87, 0x3B, 0xED, 0x7D, 0xFC, 0xF1, 0x5B, 0x4D}
};
constexpr GUID kSubtypeIeeeFloat = {
    0x00000003, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71}
};
constexpr PROPERTYKEY kPkeyAudioEndpointGuid = {
    {0x1DA5D803, 0xD492, 0x4EDD, {0x8C, 0x23, 0xE0, 0xC0, 0xFF, 0xEE, 0x7F, 0x0E}}, 4
};

constexpr HRESULT APOERR_ALREADY_INITIALIZED = static_cast<HRESULT>(0x887D0001);
constexpr HRESULT APOERR_NOT_INITIALIZED = static_cast<HRESULT>(0x887D0002);
constexpr HRESULT APOERR_FORMAT_NOT_SUPPORTED = static_cast<HRESULT>(0x887D0003);
constexpr HRESULT APOERR_INVALID_APO_CLSID = static_cast<HRESULT>(0x887D0004);
constexpr HRESULT APOERR_BUFFERS_OVERLAP = static_cast<HRESULT>(0x887D0005);
constexpr HRESULT APOERR_ALREADY_UNLOCKED = static_cast<HRESULT>(0x887D0006);
constexpr HRESULT APOERR_NUM_CONNECTIONS_INVALID = static_cast<HRESULT>(0x887D0007);

constexpr UINT32 APO_FLAG_INPLACE = 0x00000001;
constexpr UINT32 APO_FLAG_SAMPLESPERFRAME_MUST_MATCH = 0x00000002;
constexpr UINT32 APO_FLAG_FRAMESPERSECOND_MUST_MATCH = 0x00000004;
constexpr UINT32 APO_FLAG_BITSPERSAMPLE_MUST_MATCH = 0x00000008;

constexpr wchar_t kStateRootPath[] = L"SOFTWARE\\MicLock\\State";

struct ApoUncompressedAudioFormat {
    GUID guidFormatType;
    UINT32 dwSamplesPerFrame;
    UINT32 dwBytesPerSampleContainer;
    UINT32 dwValidBitsPerSample;
    FLOAT fFramesPerSecond;
    UINT32 dwChannelMask;
};

struct IAudioMediaType : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* pfCompressed) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType* pIAudioType, DWORD* pdwFlags) = 0;
    virtual const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(ApoUncompressedAudioFormat* pFmt) = 0;
};

struct APO_REG_PROPERTIES {
    CLSID clsid;
    UINT32 Flags;
    WCHAR szFriendlyName[256];
    WCHAR szCopyrightInfo[256];
    UINT32 u32MajorVersion;
    UINT32 u32MinorVersion;
    UINT32 u32MinInputConnections;
    UINT32 u32MaxInputConnections;
    UINT32 u32MinOutputConnections;
    UINT32 u32MaxOutputConnections;
    UINT32 u32MaxInstances;
    UINT32 u32NumAPOInterfaces;
    IID iidAPOInterfaceList[1];
};

struct APO_CONNECTION_DESCRIPTOR {
    UINT32 Type;
    UINT_PTR pBuffer;
    UINT32 u32MaxFrameCount;
    IAudioMediaType* pFormat;
    UINT32 u32Signature;
};

struct APOInitBaseStruct {
    UINT32 cbSize;
    CLSID clsid;
};

struct APOInitSystemEffects {
    APOInitBaseStruct APOInit;
    IPropertyStore* pAPOEndpointProperties;
    IPropertyStore* pAPOSystemEffectsProperties;
    void* pReserved;
    IMMDeviceCollection* pDeviceCollection;
};

struct IAudioProcessingObject : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* pTime) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE Initialize(UINT32 cbDataSize, BYTE* pbyData) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsInputFormatSupported(
        IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(
        IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* pu32ChannelCount) = 0;
};

struct IAudioProcessingObjectConfiguration : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE LockForProcess(
        UINT32 u32NumInputConnections, APO_CONNECTION_DESCRIPTOR** ppInputConnections,
        UINT32 u32NumOutputConnections, APO_CONNECTION_DESCRIPTOR** ppOutputConnections) = 0;
    virtual HRESULT STDMETHODCALLTYPE UnlockForProcess() = 0;
};

struct IAudioProcessingObjectRT : public IUnknown {
    virtual void STDMETHODCALLTYPE APOProcess(
        UINT32 u32NumInputConnections, APO_CONNECTION_PROPERTY** ppInputConnections,
        UINT32 u32NumOutputConnections, APO_CONNECTION_PROPERTY** ppOutputConnections) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 u32OutputFrameCount) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 u32InputFrameCount) = 0;
};

struct IAudioSystemEffects : public IUnknown {};

struct IAudioSystemEffects2 : public IAudioSystemEffects {
    virtual HRESULT STDMETHODCALLTYPE GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event) = 0;
};

std::atomic<LONG> g_dllRefCount{0};

void ExtractEndpointGuidInternal(const wchar_t* rawId, wchar_t* outBuf, int outCap) {
    if (!outBuf || outCap <= 0) return;
    if (rawId && rawId[0] != L'\0') {
        const wchar_t* sep = wcsstr(rawId, L"}.{");
        const wchar_t* start = sep ? (sep + 2) : wcschr(rawId, L'{');
        if (start) {
            const wchar_t* end = wcschr(start, L'}');
            if (end && end > start) {
                int len = static_cast<int>(end - start + 1);
                if (len < outCap) {
                    for (int i = 0; i < len; ++i) {
                        wchar_t ch = start[i];
                        outBuf[i] = (ch >= L'A' && ch <= L'Z') ? static_cast<wchar_t>(ch + 32) : ch;
                    }
                    outBuf[len] = L'\0';
                    return;
                }
            }
        }
    }
    wcsncpy(outBuf, L"default", static_cast<size_t>(outCap - 1));
    outBuf[outCap - 1] = L'\0';
}

void WriteDiagStage(const wchar_t* stage) {
    HKEY key = nullptr;
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, kStateRootPath, 0, nullptr, 0, KEY_SET_VALUE, nullptr, &key, nullptr) == ERROR_SUCCESS) {
        ULONGLONG ticks = GetTickCount64();
        RegSetValueExW(key, L"LastStageTick", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&ticks), sizeof(ticks));
        if (stage) {
            DWORD bytes = static_cast<DWORD>((std::wcslen(stage) + 1) * sizeof(wchar_t));
            RegSetValueExW(key, L"LastStage", 0, REG_SZ, reinterpret_cast<const BYTE*>(stage), bytes);
        }
        RegCloseKey(key);
    }
}

bool TryReadUncompressedFormat(IAudioMediaType* mediaType, ApoUncompressedAudioFormat* outFmt) {
    if (!mediaType) return false;
    BOOL compressed = TRUE;
    if (FAILED(mediaType->IsCompressedFormat(&compressed)) || compressed) return false;
    ApoUncompressedAudioFormat fmt{};
    if (FAILED(mediaType->GetUncompressedAudioFormat(&fmt))) return false;
    if (fmt.dwSamplesPerFrame == 0 || fmt.fFramesPerSecond <= 0.0f) return false;
    if (outFmt) *outFmt = fmt;
    return true;
}

bool IsSupportedFloatFormat(IAudioMediaType* mediaType, ApoUncompressedAudioFormat* outFmt) {
    ApoUncompressedAudioFormat fmt{};
    if (!TryReadUncompressedFormat(mediaType, &fmt)) return false;
    if (!IsEqualGUID(fmt.guidFormatType, kSubtypeIeeeFloat)) return false;
    if (fmt.dwBytesPerSampleContainer != 4 || fmt.dwValidBitsPerSample != 32) return false;
    if (outFmt) *outFmt = fmt;
    return true;
}

DWORD DefaultChannelMask(UINT32 channels) {
    switch (channels) {
        case 1: return 0x00000004; // SPEAKER_FRONT_CENTER
        case 2: return 0x00000003; // SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT
        case 4: return 0x00000033;
        case 6: return 0x0000003F;
        case 8: return 0x0000063F;
        default: return 0;
    }
}

class MicLockAudioMediaType final : public IAudioMediaType {
    std::atomic<LONG> _refCount{1};
    WAVEFORMATEXTENSIBLE _wfx{};
    ApoUncompressedAudioFormat _uncomp{};

public:
    MicLockAudioMediaType(UINT32 channels, FLOAT sampleRate, UINT32 channelMask) {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
        UINT32 mask = channelMask != 0 ? channelMask : DefaultChannelMask(channels);
        _wfx.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
        _wfx.Format.nChannels = static_cast<WORD>(channels);
        _wfx.Format.nSamplesPerSec = static_cast<DWORD>(sampleRate + 0.5f);
        _wfx.Format.wBitsPerSample = 32;
        _wfx.Format.nBlockAlign = static_cast<WORD>(channels * 4);
        _wfx.Format.nAvgBytesPerSec = _wfx.Format.nSamplesPerSec * _wfx.Format.nBlockAlign;
        _wfx.Format.cbSize = 22;
        _wfx.Samples.wValidBitsPerSample = 32;
        _wfx.dwChannelMask = mask;
        _wfx.SubFormat = kSubtypeIeeeFloat;

        _uncomp.guidFormatType = kSubtypeIeeeFloat;
        _uncomp.dwSamplesPerFrame = channels;
        _uncomp.dwBytesPerSampleContainer = 4;
        _uncomp.dwValidBitsPerSample = 32;
        _uncomp.fFramesPerSecond = sampleRate;
        _uncomp.dwChannelMask = mask;
    }

    ~MicLockAudioMediaType() {
        g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IAudioMediaType)) {
            *ppv = static_cast<IAudioMediaType*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return static_cast<ULONG>(_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    ULONG STDMETHODCALLTYPE Release() override {
        LONG next = _refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (next == 0) delete this;
        return static_cast<ULONG>(next);
    }

    HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* pfCompressed) override {
        if (!pfCompressed) return E_POINTER;
        *pfCompressed = FALSE;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType* pOther, DWORD* pdwFlags) override {
        if (!pOther || !pdwFlags) return E_POINTER;
        *pdwFlags = 0;
        ApoUncompressedAudioFormat o{};
        if (!TryReadUncompressedFormat(pOther, &o))
            return S_OK;
        DWORD flags = 0;
        if (IsEqualGUID(o.guidFormatType, _uncomp.guidFormatType))
            flags |= 0x2; // AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES
        if ((flags & 0x2) &&
            o.dwSamplesPerFrame == _uncomp.dwSamplesPerFrame &&
            o.dwBytesPerSampleContainer == _uncomp.dwBytesPerSampleContainer &&
            o.dwValidBitsPerSample == _uncomp.dwValidBitsPerSample &&
            std::fabs(o.fFramesPerSecond - _uncomp.fFramesPerSecond) < 0.5f &&
            o.dwChannelMask == _uncomp.dwChannelMask)
            flags |= 0x4 | 0x8; // EQUAL_FORMAT_DATA | EQUAL_FORMAT_USER_DATA
        *pdwFlags = flags;
        return S_OK;
    }

    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override {
        return &_wfx.Format;
    }

    HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(ApoUncompressedAudioFormat* pFmt) override {
        if (!pFmt) return E_POINTER;
        *pFmt = _uncomp;
        return S_OK;
    }
};

class MicLockBoostApo final
    : public IAudioProcessingObject
    , public IAudioProcessingObjectConfiguration
    , public IAudioProcessingObjectRT
    , public IAudioSystemEffects2 {
    std::atomic<LONG> _refCount{1};
    std::atomic<float> _gainLinear{1.0f};
    std::atomic<int> _softLimiter{1};
    UINT32 _channels = 0;
    bool _initialized = false;
    bool _locked = false;
    wchar_t _endpointGuid[64] = L"default";

    HANDLE _stopEvent = nullptr;
    HANDLE _watchThread = nullptr;

    static float DbToLinear(float db) {
        if (db <= 0.01f) return 1.0f;
        if (db > 30.0f) db = 30.0f;
        return std::pow(10.0f, db / 20.0f);
    }

    void ReloadStateFromRegistry() {
        wchar_t subKey[128]{};
        swprintf(subKey, 128, L"%s\\%s", kStateRootPath, _endpointGuid);

        HKEY key = nullptr;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, KEY_READ, &key) != ERROR_SUCCESS) {
            swprintf(subKey, 128, L"%s\\default", kStateRootPath);
            if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, KEY_READ, &key) != ERROR_SUCCESS) {
                _gainLinear.store(1.0f, std::memory_order_relaxed);
                _softLimiter.store(1, std::memory_order_relaxed);
                return;
            }
        }

        DWORD gainTenths = 0;
        DWORD size = sizeof(DWORD);
        DWORD type = 0;
        if (RegQueryValueExW(key, L"GainDbTenths", nullptr, &type, reinterpret_cast<BYTE*>(&gainTenths), &size) == ERROR_SUCCESS &&
            type == REG_DWORD) {
            if (gainTenths > 300) gainTenths = 300;
            _gainLinear.store(DbToLinear(static_cast<float>(gainTenths) / 10.0f), std::memory_order_relaxed);
        } else {
            _gainLinear.store(1.0f, std::memory_order_relaxed);
        }

        DWORD limiter = 1;
        size = sizeof(DWORD);
        if (RegQueryValueExW(key, L"SoftLimiter", nullptr, &type, reinterpret_cast<BYTE*>(&limiter), &size) == ERROR_SUCCESS &&
            type == REG_DWORD) {
            _softLimiter.store(limiter != 0 ? 1 : 0, std::memory_order_relaxed);
        } else {
            _softLimiter.store(1, std::memory_order_relaxed);
        }

        RegCloseKey(key);
    }

    void WriteHeartbeat() {
        wchar_t subKey[128]{};
        swprintf(subKey, 128, L"%s\\%s", kStateRootPath, _endpointGuid);
        HKEY key = nullptr;
        if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, nullptr, 0, KEY_SET_VALUE, nullptr, &key, nullptr) == ERROR_SUCCESS) {
            ULONGLONG ticks = GetTickCount64();
            RegSetValueExW(key, L"LastHeartbeat", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&ticks), sizeof(ticks));
            RegCloseKey(key);
        }
    }

    static DWORD WINAPI WatchThreadProc(LPVOID param) {
        auto* self = static_cast<MicLockBoostApo*>(param);
        HKEY rootKey = nullptr;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, kStateRootPath, 0, KEY_NOTIFY | KEY_READ, &rootKey) != ERROR_SUCCESS)
            return 0;

        HANDLE regEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!regEvent) {
            RegCloseKey(rootKey);
            return 0;
        }

        HANDLE handles[2] = {self->_stopEvent, regEvent};
        for (;;) {
            // Arm notification before reading so rapid slider edits during ReloadStateFromRegistry are never missed.
            if (RegNotifyChangeKeyValue(rootKey, TRUE, REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_CHANGE_NAME, regEvent, TRUE) != ERROR_SUCCESS)
                break;
            self->ReloadStateFromRegistry();
            DWORD wait = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
            if (wait != WAIT_OBJECT_0 + 1)
                break;
        }

        CloseHandle(regEvent);
        RegCloseKey(rootKey);
        return 0;
    }

    void StartWatcher() {
        if (_watchThread) return;
        _stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (_stopEvent)
            _watchThread = CreateThread(nullptr, 0, WatchThreadProc, this, 0, nullptr);
    }

    void StopWatcher() {
        if (_stopEvent) SetEvent(_stopEvent);
        if (_watchThread) {
            WaitForSingleObject(_watchThread, INFINITE);
            CloseHandle(_watchThread);
            _watchThread = nullptr;
        }
        if (_stopEvent) {
            CloseHandle(_stopEvent);
            _stopEvent = nullptr;
        }
    }

    // audiodg.exe creates APOs via COM aggregation (pUnkOuter != nullptr);
    // inner NonDelegatingUnknown manages lifetime while outer interfaces delegate to _outerUnknown.
    class NonDelegatingUnknown final : public IUnknown {
        MicLockBoostApo* _owner;
    public:
        explicit NonDelegatingUnknown(MicLockBoostApo* owner) : _owner(owner) {}

        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
            if (!ppv) return E_POINTER;
            if (IsEqualIID(riid, IID_IUnknown)) {
                *ppv = static_cast<IUnknown*>(this);
                AddRef();
                return S_OK;
            }
            if (IsEqualIID(riid, IID_IAudioProcessingObject)) {
                *ppv = static_cast<IAudioProcessingObject*>(_owner);
            } else if (IsEqualIID(riid, IID_IAudioProcessingObjectConfiguration)) {
                *ppv = static_cast<IAudioProcessingObjectConfiguration*>(_owner);
            } else if (IsEqualIID(riid, IID_IAudioProcessingObjectRT)) {
                *ppv = static_cast<IAudioProcessingObjectRT*>(_owner);
            } else if (IsEqualIID(riid, IID_IAudioSystemEffects)) {
                *ppv = static_cast<IAudioSystemEffects*>(_owner);
            } else if (IsEqualIID(riid, IID_IAudioSystemEffects2)) {
                *ppv = static_cast<IAudioSystemEffects2*>(_owner);
            } else {
                *ppv = nullptr;
                return E_NOINTERFACE;
            }
            _owner->AddRef();
            return S_OK;
        }

        ULONG STDMETHODCALLTYPE AddRef() override {
            return static_cast<ULONG>(_owner->_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
        }

        ULONG STDMETHODCALLTYPE Release() override {
            LONG next = _owner->_refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
            if (next == 0) delete _owner;
            return static_cast<ULONG>(next);
        }
    };

    NonDelegatingUnknown _nonDelegating{this};
    IUnknown* _outerUnknown = nullptr;

public:
    explicit MicLockBoostApo(IUnknown* pUnkOuter)
        : _outerUnknown(pUnkOuter ? pUnkOuter : static_cast<IUnknown*>(&_nonDelegating)) {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    }

    ~MicLockBoostApo() {
        StopWatcher();
        g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
    }

    IUnknown* NonDelegatingIUnknown() { return &_nonDelegating; }

    void SetGainForTest(float gainDb, int softLimiter) {
        _gainLinear.store(DbToLinear(gainDb), std::memory_order_relaxed);
        _softLimiter.store(softLimiter != 0 ? 1 : 0, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        return _outerUnknown->QueryInterface(riid, ppv);
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return _outerUnknown->AddRef();
    }

    ULONG STDMETHODCALLTYPE Release() override {
        return _outerUnknown->Release();
    }

    HRESULT STDMETHODCALLTYPE Reset() override { return S_OK; }

    HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* pTime) override {
        if (!pTime) return E_POINTER;
        *pTime = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps) override {
        if (!ppRegProps) return E_POINTER;
        constexpr UINT32 kNumIfaces = 5;
        size_t allocBytes = sizeof(APO_REG_PROPERTIES) + (kNumIfaces - 1) * sizeof(IID);
        auto* props = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(allocBytes));
        if (!props) return E_OUTOFMEMORY;

        std::memset(props, 0, allocBytes);
        props->clsid = CLSID_MicLockBoostApo;
        props->Flags = APO_FLAG_INPLACE |
                       APO_FLAG_SAMPLESPERFRAME_MUST_MATCH |
                       APO_FLAG_FRAMESPERSECOND_MUST_MATCH |
                       APO_FLAG_BITSPERSAMPLE_MUST_MATCH;
        wcsncpy(props->szFriendlyName, L"MicLock Software Boost APO", 255);
        wcsncpy(props->szCopyrightInfo, L"Copyright (c) 2026 President_AR", 255);
        props->u32MajorVersion = 2;
        props->u32MinorVersion = 0;
        props->u32MinInputConnections = 1;
        props->u32MaxInputConnections = 1;
        props->u32MinOutputConnections = 1;
        props->u32MaxOutputConnections = 1;
        props->u32MaxInstances = 0xFFFFFFFF;
        props->u32NumAPOInterfaces = kNumIfaces;
        props->iidAPOInterfaceList[0] = IID_IAudioProcessingObject;
        props->iidAPOInterfaceList[1] = IID_IAudioProcessingObjectConfiguration;
        props->iidAPOInterfaceList[2] = IID_IAudioProcessingObjectRT;
        props->iidAPOInterfaceList[3] = IID_IAudioSystemEffects;
        props->iidAPOInterfaceList[4] = IID_IAudioSystemEffects2;

        *ppRegProps = props;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Initialize(UINT32 cbDataSize, BYTE* pbyData) override {
        if (_initialized) return APOERR_ALREADY_INITIALIZED;
        WriteDiagStage(L"Initialize");

        if (pbyData && cbDataSize >= sizeof(APOInitSystemEffects)) {
            auto* sysInit = reinterpret_cast<const APOInitSystemEffects*>(pbyData);
            bool foundEndpoint = false;

            // Per Microsoft APOInitSystemEffects2 docs, the last item in pDeviceCollection is the audio endpoint.
            if (sysInit->pDeviceCollection) {
                UINT count = 0;
                if (SUCCEEDED(sysInit->pDeviceCollection->GetCount(&count)) && count > 0) {
                    for (UINT idx = count; idx > 0; --idx) {
                        IMMDevice* dev = nullptr;
                        if (SUCCEEDED(sysInit->pDeviceCollection->Item(idx - 1, &dev)) && dev) {
                            LPWSTR id = nullptr;
                            if (SUCCEEDED(dev->GetId(&id)) && id) {
                                bool isCaptureEndpoint = (wcsstr(id, L"{0.0.1.") != nullptr);
                                bool isAnyEndpoint = (wcsstr(id, L"}.{") != nullptr);
                                if (isCaptureEndpoint || (!foundEndpoint && isAnyEndpoint)) {
                                    ExtractEndpointGuidInternal(id, _endpointGuid, 64);
                                    foundEndpoint = true;
                                }
                                CoTaskMemFree(id);
                                if (isCaptureEndpoint) {
                                    dev->Release();
                                    break;
                                }
                            }
                            dev->Release();
                        }
                    }
                }
            }

            if (!foundEndpoint && sysInit->pAPOEndpointProperties) {
                PROPVARIANT pv;
                PropVariantInit(&pv);
                if (SUCCEEDED(sysInit->pAPOEndpointProperties->GetValue(kPkeyAudioEndpointGuid, &pv))) {
                    if (pv.vt == VT_LPWSTR && pv.pwszVal) {
                        ExtractEndpointGuidInternal(pv.pwszVal, _endpointGuid, 64);
                        foundEndpoint = true;
                    }
                    PropVariantClear(&pv);
                }
            }
        }

        _initialized = true;
        ReloadStateFromRegistry();
        WriteHeartbeat();
        StartWatcher();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE IsInputFormatSupported(
        IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) override {
        WriteDiagStage(L"FormatCheck");
        if (ppSupported) *ppSupported = nullptr;
        if (!pRequested && !pOpposite) return E_POINTER;

        ApoUncompressedAudioFormat opp{};
        bool hasOpp = false;
        if (pOpposite) {
            if (!TryReadUncompressedFormat(pOpposite, &opp))
                return APOERR_FORMAT_NOT_SUPPORTED;
            hasOpp = true;
        }

        ApoUncompressedAudioFormat req{};
        bool hasReq = false;
        if (pRequested) {
            if (!TryReadUncompressedFormat(pRequested, &req))
                return APOERR_FORMAT_NOT_SUPPORTED;
            hasReq = true;
        }

        const ApoUncompressedAudioFormat& target = hasOpp ? opp : req;

        if (hasReq &&
            IsEqualGUID(req.guidFormatType, kSubtypeIeeeFloat) &&
            req.dwBytesPerSampleContainer == 4 &&
            req.dwValidBitsPerSample == 32 &&
            req.dwSamplesPerFrame == target.dwSamplesPerFrame &&
            std::fabs(req.fFramesPerSecond - target.fFramesPerSecond) < 0.5f) {
            if (ppSupported) {
                *ppSupported = pRequested;
                pRequested->AddRef();
            }
            return S_OK;
        }

        // Return S_FALSE + suggested 32-bit IEEE float format so audiodg.exe inserts its PCM<->Float converter.
        auto* suggested = new (std::nothrow) MicLockAudioMediaType(
            target.dwSamplesPerFrame, target.fFramesPerSecond, target.dwChannelMask);
        if (!suggested) return E_OUTOFMEMORY;
        if (ppSupported)
            *ppSupported = suggested;
        else
            suggested->Release();
        return S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(
        IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) override {
        return IsInputFormatSupported(pOpposite, pRequested, ppSupported);
    }

    HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* pu32ChannelCount) override {
        if (!pu32ChannelCount) return E_POINTER;
        if (!_locked) return APOERR_NOT_INITIALIZED;
        *pu32ChannelCount = _channels;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE LockForProcess(
        UINT32 u32NumInputConnections, APO_CONNECTION_DESCRIPTOR** ppInputConnections,
        UINT32 u32NumOutputConnections, APO_CONNECTION_DESCRIPTOR** ppOutputConnections) override {
        WriteDiagStage(L"LockForProcess");
        if (u32NumInputConnections != 1 || u32NumOutputConnections != 1)
            return APOERR_NUM_CONNECTIONS_INVALID;
        if (!ppInputConnections || !ppOutputConnections || !ppInputConnections[0] || !ppOutputConnections[0])
            return E_POINTER;

        ApoUncompressedAudioFormat inFmt{};
        ApoUncompressedAudioFormat outFmt{};
        if (!IsSupportedFloatFormat(ppInputConnections[0]->pFormat, &inFmt) ||
            !IsSupportedFloatFormat(ppOutputConnections[0]->pFormat, &outFmt))
            return APOERR_FORMAT_NOT_SUPPORTED;

        if (inFmt.dwSamplesPerFrame != outFmt.dwSamplesPerFrame ||
            inFmt.fFramesPerSecond != outFmt.fFramesPerSecond)
            return APOERR_FORMAT_NOT_SUPPORTED;

        _channels = inFmt.dwSamplesPerFrame;
        _locked = true;
        ReloadStateFromRegistry();
        WriteHeartbeat();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE UnlockForProcess() override {
        if (!_locked) return APOERR_ALREADY_UNLOCKED;
        _locked = false;
        return S_OK;
    }

    void STDMETHODCALLTYPE APOProcess(
        UINT32 u32NumInputConnections, APO_CONNECTION_PROPERTY** ppInputConnections,
        UINT32 u32NumOutputConnections, APO_CONNECTION_PROPERTY** ppOutputConnections) override {
        if (u32NumInputConnections == 0 || u32NumOutputConnections == 0 ||
            !ppInputConnections || !ppOutputConnections ||
            !ppInputConnections[0] || !ppOutputConnections[0])
            return;

        const APO_CONNECTION_PROPERTY* inProp = ppInputConnections[0];
        APO_CONNECTION_PROPERTY* outProp = ppOutputConnections[0];

        const UINT32 frames = inProp->u32ValidFrameCount;
        outProp->u32ValidFrameCount = frames;
        outProp->u32BufferFlags = inProp->u32BufferFlags;

        if (frames == 0 || _channels == 0) return;

        const auto* inBuf = reinterpret_cast<const float*>(inProp->pBuffer);
        auto* outBuf = reinterpret_cast<float*>(outProp->pBuffer);
        if (!inBuf || !outBuf) return;

        const size_t totalSamples = static_cast<size_t>(frames) * _channels;

        if (inProp->u32BufferFlags != BUFFER_VALID) {
            if (inProp->u32BufferFlags == BUFFER_SILENT && outBuf != inBuf)
                std::memset(outBuf, 0, totalSamples * sizeof(float));
            return;
        }

        const float gain = _gainLinear.load(std::memory_order_relaxed);
        if (gain <= 1.0001f) {
            if (outBuf != inBuf)
                std::memcpy(outBuf, inBuf, totalSamples * sizeof(float));
            return;
        }

        const bool useLimiter = (_softLimiter.load(std::memory_order_relaxed) != 0);
        // 0.85 + 0.14 = 0.99 ceiling leaves ~0.1 dB headroom against downstream encoder clipping.
        constexpr float kKnee = 0.85f;
        constexpr float kHeadroom = 0.14f;
        constexpr float kInvHeadroom = 1.0f / kHeadroom;

        if (useLimiter) {
            for (size_t i = 0; i < totalSamples; ++i) {
                float y = inBuf[i] * gain;
                if (y > kKnee)
                    y = kKnee + kHeadroom * std::tanh((y - kKnee) * kInvHeadroom);
                else if (y < -kKnee)
                    y = -kKnee - kHeadroom * std::tanh((-y - kKnee) * kInvHeadroom);
                outBuf[i] = y;
            }
        } else {
            for (size_t i = 0; i < totalSamples; ++i) {
                float y = inBuf[i] * gain;
                if (y > 1.0f) y = 1.0f;
                else if (y < -1.0f) y = -1.0f;
                outBuf[i] = y;
            }
        }
    }

    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 u32OutputFrameCount) override {
        return u32OutputFrameCount;
    }

    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 u32InputFrameCount) override {
        return u32InputFrameCount;
    }

    HRESULT STDMETHODCALLTYPE GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE /*Event*/) override {
        if (!ppEffectsIds || !pcEffects) return E_POINTER;
        *ppEffectsIds = nullptr;
        *pcEffects = 0;
        return S_OK;
    }
};

class MicLockApoFactory final : public IClassFactory {
    std::atomic<LONG> _refCount{1};
public:
    MicLockApoFactory() { g_dllRefCount.fetch_add(1, std::memory_order_relaxed); }
    ~MicLockApoFactory() { g_dllRefCount.fetch_sub(1, std::memory_order_relaxed); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override {
        return static_cast<ULONG>(_refCount.fetch_add(1, std::memory_order_relaxed) + 1);
    }

    ULONG STDMETHODCALLTYPE Release() override {
        LONG next = _refCount.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (next == 0) delete this;
        return static_cast<ULONG>(next);
    }

    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (pUnkOuter && !IsEqualIID(riid, IID_IUnknown))
            return CLASS_E_NOAGGREGATION;

        auto* apo = new (std::nothrow) MicLockBoostApo(pUnkOuter);
        if (!apo) return E_OUTOFMEMORY;

        IUnknown* inner = apo->NonDelegatingIUnknown();
        if (pUnkOuter) {
            *ppv = inner;
            return S_OK;
        }

        HRESULT hr = inner->QueryInterface(riid, ppv);
        inner->Release();
        return hr;
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL fLock) override {
        if (fLock) g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
        else g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
        return S_OK;
    }
};

} // namespace

extern "C" {

BOOL WINAPI DllMain(HINSTANCE hInstance, DWORD reason, LPVOID /*reserved*/) {
    if (reason == DLL_PROCESS_ATTACH)
        DisableThreadLibraryCalls(hInstance);
    return TRUE;
}

HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (!IsEqualCLSID(rclsid, CLSID_MicLockBoostApo))
        return CLASS_E_CLASSNOTAVAILABLE;

    WriteDiagStage(L"DllGetClassObject");
    auto* factory = new (std::nothrow) MicLockApoFactory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

HRESULT STDAPICALLTYPE DllCanUnloadNow() {
    return (g_dllRefCount.load(std::memory_order_acquire) == 0) ? S_OK : S_FALSE;
}

void __stdcall MicLockApo_SetTestGain(IAudioProcessingObject* apo, float gainDb, int softLimiter) {
    if (!apo) return;
    static_cast<MicLockBoostApo*>(apo)->SetGainForTest(gainDb, softLimiter);
}

void __stdcall MicLockApo_ExtractEndpointGuid(const wchar_t* rawId, wchar_t* outBuf, int outCap) {
    ExtractEndpointGuidInternal(rawId, outBuf, outCap);
}

} // extern "C"
