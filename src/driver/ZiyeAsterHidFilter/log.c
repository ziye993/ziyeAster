/*++
  DbgPrint-only logger. NEVER touch filesystem/registry from this driver.
  File I/O during DriverEntry/EvtDeviceAdd caused boot hangs on this machine.
--*/

#include "log.h"

VOID
ZiyeAsterLogInit(VOID)
{
}

VOID
ZiyeAsterLog(
    _In_z_ PCSTR Text
)
{
    DbgPrintEx(DPFLTR_IHVDRIVER_ID, DPFLTR_ERROR_LEVEL, "ZiyeAster: %s\n", Text);
}

VOID
ZiyeAsterLogStatus(
    _In_z_ PCSTR Prefix,
    _In_ NTSTATUS Status
)
{
    DbgPrintEx(
        DPFLTR_IHVDRIVER_ID,
        DPFLTR_ERROR_LEVEL,
        "ZiyeAster: %s -> 0x%08X\n",
        Prefix,
        Status);
}

VOID
ZiyeAsterLog2(
    _In_z_ PCSTR Prefix,
    _In_ ULONG_PTR A,
    _In_ ULONG_PTR B
)
{
    DbgPrintEx(
        DPFLTR_IHVDRIVER_ID,
        DPFLTR_ERROR_LEVEL,
        "ZiyeAster: %s a=%p b=%p\n",
        Prefix,
        (PVOID)A,
        (PVOID)B);
}

VOID
ZiyeAsterLog3U(
    _In_z_ PCSTR Prefix,
    _In_ ULONG A,
    _In_ ULONG B,
    _In_ ULONG C
)
{
    DbgPrintEx(
        DPFLTR_IHVDRIVER_ID,
        DPFLTR_ERROR_LEVEL,
        "ZiyeAster: %s a=%u b=%u c=%u\n",
        Prefix,
        A,
        B,
        C);
}
