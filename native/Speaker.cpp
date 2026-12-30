// Windows 11 XAML diagnostics TAP for the primary Quick Settings speaker only.
// The diagnostics host owns the module for the Explorer session.
#include <windows.h>
#include <ocidl.h>
#include <roapi.h>
#include <winstring.h>
#include <xamlom.h>

static constexpr GUID tapId = {0xa065adee,0x6708,0x4688,{0x93,0x23,0xd9,0xa0,0x0e,0x1d,0x2f,0xbe}};
static constexpr GUID textBlock = {0xae2d9271,0x3b4a,0x45fc,{0x84,0x68,0xf7,0x94,0x95,0x48,0xf4,0xd5}};
static constexpr GUID uiElement = {0x676d0be9,0xb65c,0x41c6,{0xba,0x40,0x58,0xcf,0x87,0xf2,0x01,0xc1}};
static constexpr GUID framework = {0xa391d09b,0x4a99,0x4b7c,{0x9d,0x8d,0x6f,0xa5,0xd0,0x1f,0x6f,0xbf}};
static constexpr GUID dependency = {0x5c526665,0xf60e,0x4912,{0xaf,0x59,0x5f,0xe0,0x68,0x0f,0x08,0x9d}};
static constexpr GUID visualTree = {0xe75758c4,0xd25d,0x4b1d,{0x97,0x1f,0x59,0x6f,0x17,0xf1,0x2b,0xaa}};

// Stable Windows.UI.Xaml ABI slots (including six IInspectable methods).
// MinGW provides xamlom.h but not the Windows.UI.Xaml projection.
template<int slot, class... Args>
static HRESULT invoke(IInspectable* self, Args... args) {
    using Method = HRESULT (WINAPI*)(IInspectable*, Args...);
    return reinterpret_cast<Method>((*reinterpret_cast<void***>(self))[slot])(self, args...);
}
struct Ref {
    IInspectable* p = nullptr;
    Ref() = default;
    Ref(const Ref&) = delete;
    ~Ref() { if (p) p->Release(); }
    bool query(IUnknown* obj, REFIID iid) {
        return obj && SUCCEEDED(obj->QueryInterface(iid, (void**)&p)) && p;
    }
};
struct String {
    HSTRING h = nullptr;
    ~String() { WindowsDeleteString(h); }
    bool equals(PCWSTR s) { return h && !wcscmp(WindowsGetStringRawBuffer(h,nullptr),s); }
};

static bool speakerGlyph(IInspectable* obj) {
    Ref block;
    String text;
    if (!block.query(obj,textBlock) || FAILED(invoke<26>(block.p,&text.h))) return false;
    UINT32 length = 0;
    auto glyph = WindowsGetStringRawBuffer(text.h,&length);
    if (length != 1) return false;
    return (*glyph >= 0xe992 && *glyph <= 0xe995) || *glyph == 0xe74f ||
        *glyph == 0xea85 || *glyph == 0xebc5;
}

// Retain only the matching icon, never the entire Quick Settings button.
static IInspectable* findIcon(IInspectable* block) {
    String name;
    Ref helper, current, icon;
    constexpr wchar_t cls[] = L"Windows.UI.Xaml.Media.VisualTreeHelper";
    if (FAILED(WindowsCreateString(cls, ARRAYSIZE(cls)-1, &name.h)) ||
        FAILED(RoGetActivationFactory(name.h,visualTree,(void**)&helper.p)) ||
        !current.query(block,dependency)) return nullptr;
    for (int i=0; i<24; ++i) {
        IInspectable* parent = nullptr;
        if (FAILED(invoke<12>(helper.p,current.p,&parent)) || !parent) break;
        current.p->Release();
        current.p = parent;
        String type, id;
        Ref element;
        if (!icon.p && SUCCEEDED(parent->GetRuntimeClassName(&type.h)) &&
            type.equals(L"SystemTray.IconView")) icon.query(parent,uiElement);
        if (icon.p && element.query(parent,framework) &&
            SUCCEEDED(invoke<33>(element.p,&id.h)) && id.equals(L"ControlCenterButton")) {
            icon.p->AddRef();
            return icon.p;
        }
    }
    return nullptr;
}

static IXamlDiagnostics* diagnostics;
static DWORD trayThread;
static HANDLE ready;
static IInspectable* icon; // accessed only on trayThread
static bool changed;
static UINT_PTR timer;

static void CALLBACK refresh(HWND,UINT,UINT_PTR,DWORD) {
    if (!icon) return;
    HANDLE request = OpenEventW(SYNCHRONIZE,FALSE,L"Local\\VolumeControl.Speaker.Request.1");
    bool hide = request != nullptr;
    if (request) CloseHandle(request);
    if (!hide && !changed) return;
    int visibility = 0;
    if (FAILED(invoke<21>(icon,&visibility))) return;
    if (hide && visibility == 0 && SUCCEEDED(invoke<22>(icon,1))) changed = true;
    if (!hide && changed && SUCCEEDED(invoke<22>(icon,0))) changed = false;
    if (ready) {
        if (changed && SUCCEEDED(invoke<21>(icon,&visibility)) && visibility == 1) SetEvent(ready);
        else ResetEvent(ready);
    }
}

struct Tap final : IClassFactory, IObjectWithSite, IVisualTreeServiceCallback2 {
    HRESULT WINAPI QueryInterface(REFIID id,void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == IID_IUnknown || id == IID_IClassFactory) *out = static_cast<IClassFactory*>(this);
        else if (id == IID_IObjectWithSite) *out = static_cast<IObjectWithSite*>(this);
        else if (id == __uuidof(IVisualTreeServiceCallback) || id == __uuidof(IVisualTreeServiceCallback2))
            *out = static_cast<IVisualTreeServiceCallback2*>(this);
        return *out ? S_OK : E_NOINTERFACE;
    }
    ULONG WINAPI AddRef() override { return 2; }
    ULONG WINAPI Release() override { return 1; }
    HRESULT WINAPI LockServer(BOOL) override { return S_OK; }
    HRESULT WINAPI CreateInstance(IUnknown* outer,REFIID id,void** out) override {
        return outer ? CLASS_E_NOAGGREGATION : QueryInterface(id,out);
    }
    HRESULT WINAPI GetSite(REFIID id,void** out) override {
        return diagnostics ? diagnostics->QueryInterface(id,out) : E_FAIL;
    }
    HRESULT WINAPI SetSite(IUnknown* site) override {
        if (!site || diagnostics) return S_OK;
        DWORD pid = 0;
        trayThread = GetWindowThreadProcessId(FindWindowW(L"Shell_TrayWnd",nullptr),&pid);
        if (!trayThread || pid != GetCurrentProcessId()) return E_FAIL;
        HRESULT hr = site->QueryInterface(__uuidof(IXamlDiagnostics),(void**)&diagnostics);
        if (FAILED(hr)) return hr;
        return QueueUserWorkItem(observe,this,WT_EXECUTEDEFAULT) ? S_OK : E_FAIL;
    }
    static DWORD WINAPI observe(void* context) {
        HRESULT init = RoInitialize(RO_INIT_MULTITHREADED);
        IVisualTreeService* service = nullptr;
        if (SUCCEEDED(diagnostics->QueryInterface(__uuidof(IVisualTreeService),(void**)&service))) {
            auto tap = static_cast<Tap*>(context);
            if (SUCCEEDED(service->AdviseVisualTreeChange(tap))) {
                // Stop tree observation once the initial layout has settled.
                Sleep(3000);
                service->UnadviseVisualTreeChange(tap);
            }
            service->Release();
        }
        if (SUCCEEDED(init)) RoUninitialize();
        return 0;
    }
    HRESULT WINAPI OnElementStateChanged(InstanceHandle,VisualElementState,LPCWSTR) override { return S_OK; }
    HRESULT WINAPI OnVisualTreeChange(ParentChildRelation,VisualElement e,VisualMutationType mutation) override {
        if (mutation != Add || GetCurrentThreadId()!=trayThread || icon || !e.Type ||
            !wcsstr(e.Type,L"TextBlock")) return S_OK;
        Ref block;
        if (FAILED(diagnostics->GetIInspectableFromHandle(e.Handle,&block.p)) ||
            !speakerGlyph(block.p)) return S_OK;
        icon = findIcon(block.p);
        if (icon) {
            timer = SetTimer(nullptr,0,500,refresh);
            if (timer) ready = CreateEventW(nullptr,TRUE,FALSE,L"Local\\VolumeControl.Speaker.Ready.1");
            else { icon->Release(); icon = nullptr; }
        }
        return S_OK;
    }
};
static Tap tap;
extern "C" __declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID cls,REFIID iid,void** out) {
    return cls == tapId ? tap.QueryInterface(iid,out) : CLASS_E_CLASSNOTAVAILABLE;
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllCanUnloadNow() { return S_FALSE; }
