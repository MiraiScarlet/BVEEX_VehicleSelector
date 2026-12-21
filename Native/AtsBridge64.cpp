// 64bit の BVE に ATS プラグインとして読み込ませ、呼び出しを 32bit ホスト プロセスへ中継する DLL。
// 中継先は、この DLL と同じ名前に ".bridge" を付けた設定ファイルで指定する:
//   1 行目: 読み込む 32bit の ATS プラグインのパス
//   2 行目: 32bit ホスト (AtsHost32.exe) のパス
//   3 行目: パネル・サウンド配列の要素数 (省略時 256)
#include <windows.h>
#include <stdio.h>
#include <string>
#include "AtsShared.h"

static HMODULE Self;
static HANDLE Map, Request, Response, Process;
static AtsShared* Shared;
static bool IsBroken;
static int ArrayLength = 256;
static ATS_HANDLES LastHandles = { 0, 0, 0, 0 };

static const DWORD CallTimeout = 15000;

static void ShowError(const wchar_t* message)
{
    MessageBoxW(nullptr, message, L"車両選択 - 32bit ATS プラグインの中継", MB_OK | MB_ICONERROR | MB_TOPMOST);
}

static bool ReadSettings(std::wstring& target, std::wstring& host)
{
    wchar_t path[MAX_PATH * 2];
    GetModuleFileNameW(Self, path, MAX_PATH * 2);
    std::wstring settingsPath = std::wstring(path) + L".bridge";

    FILE* file = nullptr;
    if (_wfopen_s(&file, settingsPath.c_str(), L"rt, ccs=UTF-8") != 0 || !file) return false;

    wchar_t line[MAX_PATH * 2];
    std::wstring lines[3];
    for (int i = 0; i < 3 && fgetws(line, MAX_PATH * 2, file); i++)
    {
        std::wstring text = line;
        while (!text.empty() && (text.back() == L'\n' || text.back() == L'\r')) text.pop_back();
        lines[i] = text;
    }
    fclose(file);

    target = lines[0];
    host = lines[1];
    if (!lines[2].empty())
    {
        int length = _wtoi(lines[2].c_str());
        if (length > 0 && length <= ATS_MAX_ARRAY) ArrayLength = length;
    }
    return !target.empty() && !host.empty();
}

// ホストに 1 回の呼び出しを依頼して、終わるまで待つ
static bool Call(int function)
{
    if (IsBroken || !Shared) return false;

    Shared->Function = function;
    SetEvent(Request);

    HANDLE waits[2] = { Response, Process };
    DWORD result = WaitForMultipleObjects(2, waits, FALSE, CallTimeout);
    if (result == WAIT_OBJECT_0) return true;

    IsBroken = true;
    ShowError(result == WAIT_OBJECT_0 + 1
        ? L"32bit ATS プラグインのホスト プロセスが終了しました。以降、ATS プラグインは動作しません。"
        : L"32bit ATS プラグインが応答しません。以降、ATS プラグインは動作しません。");
    return false;
}

static void Start()
{
    std::wstring target, host;
    if (!ReadSettings(target, host))
    {
        IsBroken = true;
        ShowError(L"中継の設定ファイル (.bridge) を読み込めませんでした。");
        return;
    }

    wchar_t name[128];
    swprintf_s(name, L"VehicleSelectorAts_%lu_%llu", GetCurrentProcessId(), (unsigned long long)GetTickCount64());
    std::wstring mapName = std::wstring(name) + L"_map", requestName = std::wstring(name) + L"_req", responseName = std::wstring(name) + L"_res";

    Map = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(AtsShared), mapName.c_str());
    Request = CreateEventW(nullptr, FALSE, FALSE, requestName.c_str());
    Response = CreateEventW(nullptr, FALSE, FALSE, responseName.c_str());
    Shared = Map ? (AtsShared*)MapViewOfFile(Map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(AtsShared)) : nullptr;
    if (!Shared || !Request || !Response)
    {
        IsBroken = true;
        ShowError(L"32bit ATS プラグインとの共有メモリを作成できませんでした。");
        return;
    }
    ZeroMemory(Shared, sizeof(AtsShared));
    Shared->ArrayLength = ArrayLength;
    wcsncpy_s(Shared->TargetPath, target.c_str(), _TRUNCATE);

    std::wstring commandLine = L"\"" + host + L"\" " + name + L" " + std::to_wstring(GetCurrentProcessId());
    STARTUPINFOW startup = { sizeof(startup) };
    PROCESS_INFORMATION info = {};
    if (!CreateProcessW(host.c_str(), &commandLine[0], nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &info))
    {
        IsBroken = true;
        wchar_t message[1024];
        swprintf_s(message, L"32bit ATS プラグインのホストを起動できませんでした (エラー %lu)。\n%s", GetLastError(), host.c_str());
        ShowError(message);
        return;
    }
    CloseHandle(info.hThread);
    Process = info.hProcess;

    if (!Call(FnLoad)) return;
    if (Shared->Result != 1)
    {
        IsBroken = true;
        ShowError(Shared->Error);
    }
}

static void Stop()
{
    if (Shared && Process && !IsBroken) Call(FnExit);
    if (Process) { WaitForSingleObject(Process, 3000); CloseHandle(Process); Process = nullptr; }
    if (Shared) { UnmapViewOfFile(Shared); Shared = nullptr; }
    if (Map) { CloseHandle(Map); Map = nullptr; }
    if (Request) { CloseHandle(Request); Request = nullptr; }
    if (Response) { CloseHandle(Response); Response = nullptr; }
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) Self = module;
    return TRUE;
}

static void CallWithInt(int function, int value)
{
    if (IsBroken) return;
    Shared->Argument = value;
    Call(function);
}

// AtsEX の NotchDataSender は、ハンドルの段数を「レバーサ×100 + ブレーキ×10 + 力行」として 5300 番の地上子で送ってくる (後進は負)。
// 送られるのは ATS が出力した後の段数なので、性能の切替のために最終段を「最大段数 + 1」で出力する車両
// (都営 5300 形の PerformanceSwitch.dll) では、運転台の表示に無い段数になる。表示用の値だけを最大段数に収める。
static void FixNotchData(ATS_BEACONDATA& beacon)
{
    static const bool IsLegacyMode = wcsstr(GetCommandLineW(), L"/legacy") != nullptr;
    if (!IsLegacyMode || beacon.Type != 5300 || beacon.Optional <= -1000 || beacon.Optional >= 1000) return;

    int maximum = Shared->Spec.PowerNotches;
    int power = abs(beacon.Optional) % 10;
    if (maximum <= 0 || power <= maximum) return;
    beacon.Optional += beacon.Optional < 0 ? power - maximum : maximum - power;
}

extern "C" {

void __stdcall Load() { IsBroken = false; Start(); }
void __stdcall Dispose() { if (!IsBroken && Shared) Call(FnDispose); Stop(); }

int __stdcall GetPluginVersion()
{
    // Load より前に呼ばれることがあるため、BVE が要求する固定値を返す
    return 0x00020000;
}

void __stdcall SetVehicleSpec(ATS_VEHICLESPEC spec)
{
    if (IsBroken || !Shared) return;
    Shared->Spec = spec;
    Call(FnSetVehicleSpec);
}

void __stdcall Initialize(int brake) { if (Shared) CallWithInt(FnInitialize, brake); }

ATS_HANDLES __stdcall Elapse(ATS_VEHICLESTATE state, int* panel, int* sound)
{
    if (IsBroken || !Shared) return LastHandles;

    Shared->State = state;
    memcpy(Shared->Panel, panel, sizeof(int) * ArrayLength);
    memcpy(Shared->Sound, sound, sizeof(int) * ArrayLength);
    Shared->Handles = LastHandles;
    if (!Call(FnElapse)) return LastHandles;

    memcpy(panel, Shared->Panel, sizeof(int) * ArrayLength);
    memcpy(sound, Shared->Sound, sizeof(int) * ArrayLength);
    return Shared->Handles;
}

// 中継が止まったときに、運転士の操作をそのまま返せるよう覚えておく
void __stdcall SetPower(int notch) { LastHandles.Power = notch; if (Shared) CallWithInt(FnSetPower, notch); }
void __stdcall SetBrake(int notch) { LastHandles.Brake = notch; if (Shared) CallWithInt(FnSetBrake, notch); }
void __stdcall SetReverser(int position) { LastHandles.Reverser = position; if (Shared) CallWithInt(FnSetReverser, position); }
void __stdcall KeyDown(int key) { if (Shared) CallWithInt(FnKeyDown, key); }
void __stdcall KeyUp(int key) { if (Shared) CallWithInt(FnKeyUp, key); }
void __stdcall HornBlow(int type) { if (Shared) CallWithInt(FnHornBlow, type); }
void __stdcall DoorOpen() { if (!IsBroken && Shared) Call(FnDoorOpen); }
void __stdcall DoorClose() { if (!IsBroken && Shared) Call(FnDoorClose); }
void __stdcall SetSignal(int signal) { if (Shared) CallWithInt(FnSetSignal, signal); }

void __stdcall SetBeaconData(ATS_BEACONDATA beacon)
{
    if (IsBroken || !Shared) return;
    Shared->Beacon = beacon;
    FixNotchData(Shared->Beacon);
    Call(FnSetBeaconData);
}

}
