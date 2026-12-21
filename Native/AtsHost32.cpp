// 32bit の ATS プラグインを読み込み、64bit 中継 DLL からの呼び出しを実行するホスト プロセス。
// 使い方: AtsHost32.exe <共有名> <親プロセス ID>
#include <windows.h>
#include <objbase.h>
#include <stdio.h>
#include "AtsShared.h"

typedef void(__stdcall* PFN_VOID)();
typedef int(__stdcall* PFN_INT_VOID)();
typedef void(__stdcall* PFN_VOID_INT)(int);
typedef void(__stdcall* PFN_SPEC)(ATS_VEHICLESPEC);
typedef ATS_HANDLES(__stdcall* PFN_ELAPSE)(ATS_VEHICLESTATE, int*, int*);
typedef void(__stdcall* PFN_BEACON)(ATS_BEACONDATA);

static HMODULE Target;
static PFN_VOID pLoad, pDispose, pDoorOpen, pDoorClose;
static PFN_INT_VOID pGetPluginVersion;
static PFN_SPEC pSetVehicleSpec;
static PFN_VOID_INT pInitialize, pSetPower, pSetBrake, pSetReverser, pKeyDown, pKeyUp, pHornBlow, pSetSignal;
static PFN_ELAPSE pElapse;
static PFN_BEACON pSetBeaconData;

// 確保した範囲のすぐ後ろへ少しだけ書き込んでしまうプラグインがある (MotorMaster.dll の CSV 読込など)。
// BVE5 では表面化しにくいが、このホストではヒープ破損で落ちることがあるため、
// プラグインが使う C ランタイム (ucrtbase.dll) のメモリ確保に余白を足して吸収する。
static const SIZE_T HeapPadding = 64;

typedef LPVOID(WINAPI* PFN_HEAPALLOC)(HANDLE, DWORD, SIZE_T);
typedef LPVOID(WINAPI* PFN_HEAPREALLOC)(HANDLE, DWORD, LPVOID, SIZE_T);
static PFN_HEAPALLOC OriginalHeapAlloc;
static PFN_HEAPREALLOC OriginalHeapReAlloc;

static LPVOID WINAPI PaddedHeapAlloc(HANDLE heap, DWORD flags, SIZE_T size)
{
    SIZE_T padded = size + HeapPadding;
    return OriginalHeapAlloc(heap, flags | HEAP_ZERO_MEMORY, padded < size ? size : padded);
}

static LPVOID WINAPI PaddedHeapReAlloc(HANDLE heap, DWORD flags, LPVOID block, SIZE_T size)
{
    SIZE_T padded = size + HeapPadding;
    return OriginalHeapReAlloc(heap, flags | HEAP_ZERO_MEMORY, block, padded < size ? size : padded);
}

static void PadRuntimeHeap()
{
    BYTE* base = (BYTE*)LoadLibraryW(L"ucrtbase.dll");
    if (!base) return;

    IMAGE_NT_HEADERS* headers = (IMAGE_NT_HEADERS*)(base + ((IMAGE_DOS_HEADER*)base)->e_lfanew);
    IMAGE_DATA_DIRECTORY& imports = headers->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!imports.VirtualAddress) return;

    for (IMAGE_IMPORT_DESCRIPTOR* module = (IMAGE_IMPORT_DESCRIPTOR*)(base + imports.VirtualAddress); module->Name; module++)
    {
        if (!module->OriginalFirstThunk) continue;
        IMAGE_THUNK_DATA* name = (IMAGE_THUNK_DATA*)(base + module->OriginalFirstThunk);
        IMAGE_THUNK_DATA* entry = (IMAGE_THUNK_DATA*)(base + module->FirstThunk);
        for (; name->u1.AddressOfData; name++, entry++)
        {
            if (IMAGE_SNAP_BY_ORDINAL(name->u1.Ordinal)) continue;
            const char* function = (const char*)((IMAGE_IMPORT_BY_NAME*)(base + name->u1.AddressOfData))->Name;
            bool isAlloc = strcmp(function, "HeapAlloc") == 0, isReAlloc = strcmp(function, "HeapReAlloc") == 0;
            if (!isAlloc && !isReAlloc) continue;

            DWORD protection;
            if (!VirtualProtect(&entry->u1.Function, sizeof(entry->u1.Function), PAGE_READWRITE, &protection)) continue;
            if (isAlloc)
            {
                OriginalHeapAlloc = (PFN_HEAPALLOC)entry->u1.Function;
                entry->u1.Function = (ULONG_PTR)PaddedHeapAlloc;
            }
            else
            {
                OriginalHeapReAlloc = (PFN_HEAPREALLOC)entry->u1.Function;
                entry->u1.Function = (ULONG_PTR)PaddedHeapReAlloc;
            }
            VirtualProtect(&entry->u1.Function, sizeof(entry->u1.Function), protection, &protection);
        }
    }
}

// 32bit DLL の関数名は「Load」のほか、__stdcall の装飾付き「_Load@0」で公開されていることがある
static FARPROC Find(const char* name, int argBytes)
{
    FARPROC proc = GetProcAddress(Target, name);
    if (proc) return proc;
    char decorated[64];
    sprintf_s(decorated, "_%s@%d", name, argBytes);
    return GetProcAddress(Target, decorated);
}

static bool LoadTarget(AtsShared* shared)
{
    // 依存 DLL を元のプラグインのフォルダから探せるようにする
    wchar_t directory[MAX_PATH * 2];
    wcscpy_s(directory, shared->TargetPath);
    wchar_t* slash = wcsrchr(directory, L'\\');
    if (slash) *slash = 0;
    SetDllDirectoryW(directory);

    Target = LoadLibraryExW(shared->TargetPath, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!Target)
    {
        swprintf_s(shared->Error, L"32bit の ATS プラグインを読み込めませんでした (エラー %lu)。\n%s", GetLastError(), shared->TargetPath);
        return false;
    }

    pLoad = (PFN_VOID)Find("Load", 0);
    pDispose = (PFN_VOID)Find("Dispose", 0);
    pGetPluginVersion = (PFN_INT_VOID)Find("GetPluginVersion", 0);
    pSetVehicleSpec = (PFN_SPEC)Find("SetVehicleSpec", sizeof(ATS_VEHICLESPEC));
    pInitialize = (PFN_VOID_INT)Find("Initialize", 4);
    // 戻り値の構造体は隠し引数 (ポインター) で返るため、装飾名の引数サイズにはその 4 バイトも含まれる
    pElapse = (PFN_ELAPSE)Find("Elapse", sizeof(ATS_VEHICLESTATE) + 12);
    pSetPower = (PFN_VOID_INT)Find("SetPower", 4);
    pSetBrake = (PFN_VOID_INT)Find("SetBrake", 4);
    pSetReverser = (PFN_VOID_INT)Find("SetReverser", 4);
    pKeyDown = (PFN_VOID_INT)Find("KeyDown", 4);
    pKeyUp = (PFN_VOID_INT)Find("KeyUp", 4);
    pHornBlow = (PFN_VOID_INT)Find("HornBlow", 4);
    pDoorOpen = (PFN_VOID)Find("DoorOpen", 0);
    pDoorClose = (PFN_VOID)Find("DoorClose", 0);
    pSetSignal = (PFN_VOID_INT)Find("SetSignal", 4);
    pSetBeaconData = (PFN_BEACON)Find("SetBeaconData", sizeof(ATS_BEACONDATA));

    if (!pElapse)
    {
        swprintf_s(shared->Error, L"ATS プラグインとして必要な関数 (Elapse) が見つかりません。\n%s", shared->TargetPath);
        return false;
    }
    return true;
}

static void Dispatch(AtsShared* s)
{
    switch (s->Function)
    {
    case FnLoad:
        s->Result = LoadTarget(s) ? 1 : 0;
        if (s->Result && pLoad) pLoad();
        break;
    case FnDispose: if (pDispose) pDispose(); break;
    case FnGetPluginVersion: s->Result = pGetPluginVersion ? pGetPluginVersion() : 0x00020000; break;
    case FnSetVehicleSpec: if (pSetVehicleSpec) pSetVehicleSpec(s->Spec); break;
    case FnInitialize: if (pInitialize) pInitialize(s->Argument); break;
    case FnElapse: if (pElapse) s->Handles = pElapse(s->State, s->Panel, s->Sound); break;
    case FnSetPower: if (pSetPower) pSetPower(s->Argument); break;
    case FnSetBrake: if (pSetBrake) pSetBrake(s->Argument); break;
    case FnSetReverser: if (pSetReverser) pSetReverser(s->Argument); break;
    case FnKeyDown: if (pKeyDown) pKeyDown(s->Argument); break;
    case FnKeyUp: if (pKeyUp) pKeyUp(s->Argument); break;
    case FnHornBlow: if (pHornBlow) pHornBlow(s->Argument); break;
    case FnDoorOpen: if (pDoorOpen) pDoorOpen(); break;
    case FnDoorClose: if (pDoorClose) pDoorClose(); break;
    case FnSetSignal: if (pSetSignal) pSetSignal(s->Argument); break;
    case FnSetBeaconData: if (pSetBeaconData) pSetBeaconData(s->Beacon); break;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR, int)
{
    int argc = 0;
    wchar_t** argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argc < 3) return 2;

    const wchar_t* name = argv[1];
    DWORD parentId = (DWORD)_wtoi(argv[2]);

    wchar_t mapName[256], requestName[256], responseName[256];
    swprintf_s(mapName, L"%s_map", name);
    swprintf_s(requestName, L"%s_req", name);
    swprintf_s(responseName, L"%s_res", name);

    HANDLE map = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, mapName);
    HANDLE request = OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, requestName);
    HANDLE response = OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, responseName);
    HANDLE parent = OpenProcess(SYNCHRONIZE, FALSE, parentId);
    if (!map || !request || !response || !parent) return 3;

    AtsShared* shared = (AtsShared*)MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(AtsShared));
    if (!shared) return 4;

    PadRuntimeHeap();
    // BVE はプラグインを画面のスレッド (COM 初期化済みの STA) から呼ぶ。XAudio2 で音を出すプラグインなどがこれを前提にしている
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

    HANDLE waits[2] = { request, parent };
    for (;;)
    {
        // BVE が終了した (親プロセスが消えた) ときもホストを終了する
        DWORD result = MsgWaitForMultipleObjects(2, waits, FALSE, INFINITE, QS_ALLINPUT);
        if (result == WAIT_OBJECT_0 + 2)
        {
            // プラグインが作ったウィンドウや COM のメッセージを処理する
            MSG message;
            while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
            {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
            continue;
        }
        if (result != WAIT_OBJECT_0) break;

        int function = shared->Function;
        if (function != FnExit) Dispatch(shared);
        SetEvent(response);
        if (function == FnExit) break;
    }

    // プラグインの Dispose は済んでいる。DLL の後片付け (音声スレッドの終了待ちなど) で止まるプラグインがあるため、
    // FreeLibrary や通常の終了処理は通さず、すぐに終了する
    TerminateProcess(GetCurrentProcess(), 0);
    return 0;
}
