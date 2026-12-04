#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <mmreg.h>
#include <ks.h>
#include <ksmedia.h>
#include <audioapotypes.h>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <chrono>

static const CLSID CLSID_MicLockBoostApo = {
    0xB6E3A41F, 0x9D2C, 0x4E8B, {0x8C, 0x71, 0x5A, 0x3F, 0x19, 0xD2, 0xE4, 0x01}
};
static const IID IID_IAudioProcessingObject = {
    0xFD7F2B29, 0x24D0, 0x4B5C, {0xB1, 0x77, 0x59, 0x2C, 0x39, 0xF9, 0xCA, 0x10}
};
static const IID IID_IAudioProcessingObjectConfiguration = {
    0x0E5ED805, 0xABA6, 0x49C3, {0x8F, 0x9A, 0x2B, 0x8C, 0x88, 0x9C, 0x4F, 0xA8}
};
static const IID IID_IAudioProcessingObjectRT = {
    0x9E1D6A6D, 0xDDBC, 0x4E95, {0xA4, 0xC7, 0xAD, 0x64, 0xBA, 0x37, 0x84, 0x6C}
};
static const IID IID_IAudioSystemEffects = {
    0x5FA00F27, 0xADD6, 0x499A, {0x8A, 0x9D, 0x6B, 0x98, 0x52, 0x1F, 0xA7, 0x5B}
};
static const IID IID_IAudioSystemEffects2 = {
    0xBAFE99D2, 0x7436, 0x44CE, {0x9E, 0x0E, 0x4D, 0x89, 0xAF, 0xBF, 0xFF, 0x56}
};
static const GUID kSubtypeIeeeFloat = {
    0x00000003, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71}
};
static const GUID kSubtypePcm = {
    0x00000001, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71}
};
static const IID IID_IAudioMediaType = {
    0x4E997F73, 0xB71F, 0x4798, {0x87, 0x3B, 0xED, 0x7D, 0xFC, 0xF1, 0x5B, 0x4D}
};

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

struct IAudioProcessingObject : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* pTime) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps) = 0;
    virtual HRESULT STDMETHODCALLTYPE Initialize(UINT32 cbDataSize, BYTE* pbyData) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType* pOpposite, IAudioMediaType* pRequested, IAudioMediaType** ppSupported) = 0;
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

// Direct test helper exports (present only for deterministic testing without HKLM admin rights)
typedef void(__stdcall* PFN_TestConfigure)(IAudioProcessingObject* apo, float gainDb, int softLimiter);
typedef void(__stdcall* PFN_ExtractGuid)(const wchar_t* rawId, wchar_t* outBuf, int outCap);
typedef HRESULT(__stdcall* PFN_DllGetClassObject)(REFCLSID, REFIID, LPVOID*);

class FakeFloatMediaType final : public IAudioMediaType {
    LONG _refs = 1;
    WAVEFORMATEXTENSIBLE _wfx{};
    ApoUncompressedAudioFormat _uncomp{};
public:
    FakeFloatMediaType(UINT32 channels, FLOAT sampleRate, bool isPcm16 = false) {
        WORD bits = isPcm16 ? 16 : 32;
        WORD bytesPerSample = isPcm16 ? 2 : 4;
        GUID sub = isPcm16 ? kSubtypePcm : kSubtypeIeeeFloat;
        _wfx.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
        _wfx.Format.nChannels = static_cast<WORD>(channels);
        _wfx.Format.nSamplesPerSec = static_cast<DWORD>(sampleRate);
        _wfx.Format.wBitsPerSample = bits;
        _wfx.Format.nBlockAlign = static_cast<WORD>(channels * bytesPerSample);
        _wfx.Format.nAvgBytesPerSec = _wfx.Format.nSamplesPerSec * _wfx.Format.nBlockAlign;
        _wfx.Format.cbSize = 22;
        _wfx.Samples.wValidBitsPerSample = bits;
        _wfx.dwChannelMask = (channels == 1) ? SPEAKER_FRONT_CENTER : (SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT);
        _wfx.SubFormat = sub;

        _uncomp.guidFormatType = sub;
        _uncomp.dwSamplesPerFrame = channels;
        _uncomp.dwBytesPerSampleContainer = bytesPerSample;
        _uncomp.dwValidBitsPerSample = bits;
        _uncomp.fFramesPerSecond = sampleRate;
        _uncomp.dwChannelMask = _wfx.dwChannelMask;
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
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&_refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG r = InterlockedDecrement(&_refs);
        if (r == 0) delete this;
        return r;
    }
    HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* pfCompressed) override {
        if (!pfCompressed) return E_POINTER;
        *pfCompressed = FALSE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType* pOther, DWORD* pdwFlags) override {
        if (!pOther || !pdwFlags) return E_POINTER;
        ApoUncompressedAudioFormat o{};
        pOther->GetUncompressedAudioFormat(&o);
        *pdwFlags = (o.dwSamplesPerFrame == _uncomp.dwSamplesPerFrame &&
                     o.fFramesPerSecond == _uncomp.fFramesPerSecond &&
                     IsEqualGUID(o.guidFormatType, _uncomp.guidFormatType)) ? 0 : 1;
        return (*pdwFlags == 0) ? S_OK : S_FALSE;
    }
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override { return &_wfx.Format; }
    HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(ApoUncompressedAudioFormat* pFmt) override {
        if (!pFmt) return E_POINTER;
        *pFmt = _uncomp;
        return S_OK;
    }
};

#define CHECK(cond, msg) do { if (!(cond)) { std::fprintf(stderr, "FAIL: %s\n", msg); return 1; } } while (0)

int main() {
    HMODULE dll = LoadLibraryW(L"build\\MicLockApo.dll");
    CHECK(dll != nullptr, "Failed to load build\\MicLockApo.dll");

    auto getClassObj = reinterpret_cast<PFN_DllGetClassObject>(GetProcAddress(dll, "DllGetClassObject"));
    CHECK(getClassObj != nullptr, "DllGetClassObject export missing");

    auto testConfigure = reinterpret_cast<PFN_TestConfigure>(GetProcAddress(dll, "MicLockApo_SetTestGain"));
    auto extractGuid = reinterpret_cast<PFN_ExtractGuid>(GetProcAddress(dll, "MicLockApo_ExtractEndpointGuid"));
    CHECK(testConfigure != nullptr, "MicLockApo_SetTestGain export missing");
    CHECK(extractGuid != nullptr, "MicLockApo_ExtractEndpointGuid export missing");

    // 1. Endpoint GUID normalization
    wchar_t normBuf[128]{};
    extractGuid(L"{0.0.1.00000000}.{a499086d-39ba-42d6-9db4-a7d293491d55}", normBuf, 128);
    CHECK(wcscmp(normBuf, L"{a499086d-39ba-42d6-9db4-a7d293491d55}") == 0, "ExtractEndpointGuid full MMDevice ID failed");
    extractGuid(L"", normBuf, 128);
    CHECK(wcscmp(normBuf, L"default") == 0, "ExtractEndpointGuid empty fallback failed");

    // 2. COM creation (both aggregated like audiodg.exe and standalone) and all 5 APO interfaces
    IClassFactory* factory = nullptr;
    CHECK(SUCCEEDED(getClassObj(CLSID_MicLockBoostApo, IID_IClassFactory, reinterpret_cast<void**>(&factory))), "DllGetClassObject failed");

    struct FakeOuterAggregator final : public IUnknown {
        LONG refs = 1;
        IUnknown* inner = nullptr;
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override {
            if (IsEqualIID(riid, IID_IUnknown)) { *ppv = static_cast<IUnknown*>(this); AddRef(); return S_OK; }
            return inner ? inner->QueryInterface(riid, ppv) : E_NOINTERFACE;
        }
        ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
        ULONG STDMETHODCALLTYPE Release() override { return InterlockedDecrement(&refs); }
    } outer;

    CHECK(factory->CreateInstance(&outer, IID_IAudioProcessingObject, reinterpret_cast<void**>(&outer.inner)) == CLASS_E_NOAGGREGATION,
          "Aggregated CreateInstance with non-IUnknown must return CLASS_E_NOAGGREGATION");
    CHECK(SUCCEEDED(factory->CreateInstance(&outer, IID_IUnknown, reinterpret_cast<void**>(&outer.inner))) && outer.inner != nullptr,
          "Aggregated CreateInstance(pUnkOuter, IID_IUnknown) failed");

    IAudioProcessingObject* aggApo = nullptr;
    CHECK(SUCCEEDED(outer.inner->QueryInterface(IID_IAudioProcessingObject, reinterpret_cast<void**>(&aggApo))) && aggApo != nullptr,
          "Aggregated QI IAudioProcessingObject failed");
    CHECK(outer.refs == 2, "Aggregated interface QI must delegate AddRef to outer unknown");

    IAudioProcessingObjectRT* aggRt = nullptr;
    CHECK(SUCCEEDED(aggApo->QueryInterface(IID_IAudioProcessingObjectRT, reinterpret_cast<void**>(&aggRt))) && aggRt != nullptr,
          "Aggregated cross-interface QI must delegate through outer unknown");
    CHECK(outer.refs == 3, "Cross-interface QI must increment outer refcount");
    aggRt->Release();
    aggApo->Release();
    CHECK(outer.refs == 1, "Releasing aggregated interfaces must restore outer refcount");
    outer.inner->Release();
    outer.inner = nullptr;

    IAudioProcessingObject* apo = nullptr;
    CHECK(SUCCEEDED(factory->CreateInstance(nullptr, IID_IAudioProcessingObject, reinterpret_cast<void**>(&apo))), "CreateInstance failed");
    factory->Release();

    IAudioProcessingObjectConfiguration* cfg = nullptr;
    IAudioProcessingObjectRT* rt = nullptr;
    IAudioSystemEffects* sfx = nullptr;
    IAudioSystemEffects2* sfx2 = nullptr;
    CHECK(SUCCEEDED(apo->QueryInterface(IID_IAudioProcessingObjectConfiguration, reinterpret_cast<void**>(&cfg))), "QI Configuration failed");
    CHECK(SUCCEEDED(apo->QueryInterface(IID_IAudioProcessingObjectRT, reinterpret_cast<void**>(&rt))), "QI RT failed");
    CHECK(SUCCEEDED(apo->QueryInterface(IID_IAudioSystemEffects, reinterpret_cast<void**>(&sfx))), "QI SystemEffects failed");
    CHECK(SUCCEEDED(apo->QueryInterface(IID_IAudioSystemEffects2, reinterpret_cast<void**>(&sfx2))), "QI SystemEffects2 failed");

    APO_REG_PROPERTIES* props = nullptr;
    CHECK(SUCCEEDED(apo->GetRegistrationProperties(&props)) && props != nullptr, "GetRegistrationProperties failed");
    CHECK(props->u32NumAPOInterfaces == 5, "Expected 5 APO interfaces");
    CHECK(props->u32MajorVersion == 2 && props->u32MinorVersion == 0, "Expected APO version 2.0");
    CoTaskMemFree(props);

    HNSTIME lat = 999;
    CHECK(SUCCEEDED(apo->GetLatency(&lat)) && lat == 0, "Expected 0 latency");

    auto* fmt = new FakeFloatMediaType(2, 48000.0f);
    auto* pcm16 = new FakeFloatMediaType(2, 48000.0f, true);
    IAudioMediaType* supported = nullptr;
    CHECK(apo->IsInputFormatSupported(nullptr, fmt, &supported) == S_OK && supported != nullptr, "IsInputFormatSupported float failed");
    supported->Release();
    supported = nullptr;
    CHECK(apo->IsOutputFormatSupported(fmt, fmt, &supported) == S_OK && supported != nullptr, "IsOutputFormatSupported float failed");
    supported->Release();

    // Hardware mic pins negotiate 16-bit PCM; APO must return S_FALSE + suggested 32-bit float format.
    supported = nullptr;
    CHECK(apo->IsInputFormatSupported(fmt, pcm16, &supported) == S_FALSE && supported != nullptr, "IsInputFormatSupported PCM16 must return S_FALSE + float suggestion");
    ApoUncompressedAudioFormat sugFmt{};
    CHECK(SUCCEEDED(supported->GetUncompressedAudioFormat(&sugFmt)) &&
          IsEqualGUID(sugFmt.guidFormatType, kSubtypeIeeeFloat) &&
          sugFmt.dwSamplesPerFrame == 2 && sugFmt.dwValidBitsPerSample == 32,
          "Suggested format must be 2ch 32-bit float");
    CHECK(supported->GetAudioFormat() != nullptr && supported->GetAudioFormat()->wBitsPerSample == 32, "Suggested WAVEFORMATEX invalid");
    DWORD eqFlags = 0;
    CHECK(SUCCEEDED(supported->IsEqual(fmt, &eqFlags)) && (eqFlags & 0x6) == 0x6, "Suggested IsEqual failed");
    supported->Release();

    supported = nullptr;
    CHECK(apo->IsInputFormatSupported(nullptr, pcm16, &supported) == S_FALSE && supported != nullptr, "IsInputFormatSupported PCM16 with null opposite failed");
    supported->Release();
    pcm16->Release();

    // Initialize must accept APOInitBaseStruct even when Windows passes a non-APO struct GUID, and reject double-init.
    struct { UINT32 cbSize; CLSID clsid; } fakeInit{ 20, kSubtypeIeeeFloat };
    CHECK(apo->Initialize(sizeof(fakeInit), reinterpret_cast<BYTE*>(&fakeInit)) == S_OK, "Initial Initialize failed");
    CHECK(apo->Initialize(0, nullptr) == static_cast<HRESULT>(0x887D0001), "Double Initialize must return APOERR_ALREADY_INITIALIZED");

    constexpr UINT32 kFrames = 480;
    float buf[kFrames * 2]{};
    float outBuf[kFrames * 2]{};
    APO_CONNECTION_DESCRIPTOR inDesc{0, reinterpret_cast<UINT_PTR>(buf), kFrames, fmt, 0x41504F43};
    APO_CONNECTION_DESCRIPTOR outDesc{0, reinterpret_cast<UINT_PTR>(buf), kFrames, fmt, 0x41504F43};
    APO_CONNECTION_DESCRIPTOR* pInDesc = &inDesc;
    APO_CONNECTION_DESCRIPTOR* pOutDesc = &outDesc;
    CHECK(SUCCEEDED(cfg->LockForProcess(1, &pInDesc, 1, &pOutDesc)), "LockForProcess failed");

    UINT32 chCount = 0;
    CHECK(SUCCEEDED(apo->GetInputChannelCount(&chCount)) && chCount == 2, "GetInputChannelCount failed");

    APO_CONNECTION_PROPERTY inProp{reinterpret_cast<UINT_PTR>(buf), kFrames, BUFFER_VALID, 0x41504F50};
    APO_CONNECTION_PROPERTY outProp{reinterpret_cast<UINT_PTR>(buf), kFrames, BUFFER_VALID, 0x41504F50};
    APO_CONNECTION_PROPERTY* pInProp = &inProp;
    APO_CONNECTION_PROPERTY* pOutProp = &outProp;

    // 3. 0 dB bit-exact passthrough (in-place and out-of-place)
    testConfigure(apo, 0.0f, 1);
    for (UINT32 i = 0; i < kFrames * 2; ++i) buf[i] = 0.12345f;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(buf[0] == 0.12345f && buf[959] == 0.12345f, "0 dB passthrough not bit-exact");

    outProp.pBuffer = reinterpret_cast<UINT_PTR>(outBuf);
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(outBuf[0] == 0.12345f && outBuf[959] == 0.12345f, "0 dB out-of-place passthrough failed");
    outProp.pBuffer = reinterpret_cast<UINT_PTR>(buf);

    // 4. +12.0 dB linear gain (~3.98107x)
    testConfigure(apo, 12.0f, 1);
    for (UINT32 i = 0; i < kFrames * 2; ++i) buf[i] = 0.1f;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(std::fabs(buf[0] - 0.398107f) < 0.001f, "+12 dB gain mismatch");

    // 5. +30.0 dB with soft limiter vs hard clip (softLimiter = 0)
    testConfigure(apo, 30.0f, 1);
    for (UINT32 i = 0; i < kFrames * 2; ++i) buf[i] = (i % 2 == 0) ? 0.5f : -0.5f;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(buf[0] > 0.85f && buf[0] < 1.0f, "+30 dB positive soft limiter out of expected range");
    CHECK(buf[1] < -0.85f && buf[1] > -1.0f, "+30 dB negative soft limiter out of expected range");

    testConfigure(apo, 30.0f, 0);
    for (UINT32 i = 0; i < kFrames * 2; ++i) buf[i] = (i % 2 == 0) ? 0.5f : -0.5f;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(buf[0] == 1.0f && buf[1] == -1.0f, "Hard clip (softLimiter=0) must clamp to +/-1.0");

    // 6. BUFFER_SILENT, BUFFER_INVALID, and 0-frame safety
    buf[0] = 0.25f;
    inProp.u32BufferFlags = BUFFER_SILENT;
    outProp.u32BufferFlags = BUFFER_VALID;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(outProp.u32BufferFlags == BUFFER_SILENT, "BUFFER_SILENT must propagate BUFFER_SILENT");

    inProp.u32BufferFlags = BUFFER_INVALID;
    outProp.u32BufferFlags = BUFFER_VALID;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);
    CHECK(outProp.u32BufferFlags == BUFFER_INVALID, "BUFFER_INVALID must propagate BUFFER_INVALID");

    inProp.u32BufferFlags = BUFFER_VALID;
    inProp.u32ValidFrameCount = 0;
    rt->APOProcess(1, &pInProp, 1, &pOutProp);

    // 7. Latency benchmark (10,000 x 480-frame stereo buffers)
    inProp.u32ValidFrameCount = kFrames;
    testConfigure(apo, 18.0f, 1);
    auto t0 = std::chrono::steady_clock::now();
    for (int iter = 0; iter < 10000; ++iter) {
        buf[0] = 0.05f;
        rt->APOProcess(1, &pInProp, 1, &pOutProp);
    }
    auto t1 = std::chrono::steady_clock::now();
    double avgUs = std::chrono::duration<double, std::micro>(t1 - t0).count() / 10000.0;
    std::printf("AVG_BUFFER_LATENCY_US=%.3f\n", avgUs);
    CHECK(avgUs < 50.0, "APOProcess latency unexpectedly high");

    cfg->UnlockForProcess();
    fmt->Release();
    sfx2->Release();
    sfx->Release();
    rt->Release();
    cfg->Release();
    apo->Release();
    FreeLibrary(dll);

    std::printf("ALL APO TESTS PASSED\n");
    return 0;
}
