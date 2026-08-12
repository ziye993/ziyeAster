#pragma once

#include <ntddk.h>

VOID ZiyeAsterLogInit(VOID);
VOID ZiyeAsterLog(_In_z_ PCSTR Text);
VOID ZiyeAsterLogStatus(_In_z_ PCSTR Prefix, _In_ NTSTATUS Status);
VOID ZiyeAsterLog2(_In_z_ PCSTR Prefix, _In_ ULONG_PTR A, _In_ ULONG_PTR B);
VOID ZiyeAsterLog3U(_In_z_ PCSTR Prefix, _In_ ULONG A, _In_ ULONG B, _In_ ULONG C);
