// 64bit 中継 DLL と 32bit ホストの間で共有するデータの定義。
// 両方で同じレイアウトになるよう、明示的に 8 バイト境界でそろえる。
#pragma once
#include <windows.h>

#pragma pack(push, 8)

struct ATS_VEHICLESPEC { int BrakeNotches; int PowerNotches; int AtsNotch; int B67Notch; int Cars; };
struct ATS_VEHICLESTATE { double Location; float Speed; int Time; float BcPressure; float MrPressure; float ErPressure; float BpPressure; float SapPressure; float Current; };
struct ATS_BEACONDATA { int Type; int Signal; float Distance; int Optional; };
struct ATS_HANDLES { int Brake; int Power; int Reverser; int ConstantSpeed; };

enum AtsFunction : int
{
    FnNone = 0, FnLoad, FnDispose, FnGetPluginVersion, FnSetVehicleSpec, FnInitialize, FnElapse,
    FnSetPower, FnSetBrake, FnSetReverser, FnKeyDown, FnKeyUp, FnHornBlow, FnDoorOpen, FnDoorClose,
    FnSetSignal, FnSetBeaconData, FnExit,
};

#define ATS_MAX_ARRAY 4096

struct AtsShared
{
    int Function;
    int Argument;
    int Result;          // GetPluginVersion の戻り値、Load の成否 (1 = 成功)
    int ArrayLength;     // パネル・サウンド配列の要素数
    ATS_VEHICLESPEC Spec;
    ATS_VEHICLESTATE State;
    ATS_BEACONDATA Beacon;
    ATS_HANDLES Handles;
    int Panel[ATS_MAX_ARRAY];
    int Sound[ATS_MAX_ARRAY];
    wchar_t TargetPath[MAX_PATH * 2]; // 読み込む 32bit DLL
    wchar_t Error[1024];              // ホスト側で起きたエラー
};

#pragma pack(pop)
