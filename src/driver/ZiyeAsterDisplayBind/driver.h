#pragma once

#include <ntddk.h>
#include <wdf.h>
#include "../../common/ZiyeAsterDisplayBindProtocol.h"

#define ZIYEASTER_DISPLAYBIND_POOL_TAG 'BdAZ'

typedef struct _DISPLAYBIND_STATE {
    WDFDEVICE ControlDevice;
    KSPIN_LOCK Lock;
    BOOLEAN BindingEnabled;
    ZIYEASTER_DISPLAYBIND_SET_BINDING Binding;
    ZIYEASTER_DISPLAYBIND_TARGETS Targets;
} DISPLAYBIND_STATE;

extern DISPLAYBIND_STATE g_DisplayBind;

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_UNLOAD DisplayBindEvtDriverUnload;
EVT_WDF_OBJECT_CONTEXT_CLEANUP DisplayBindEvtDriverContextCleanup;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL DisplayBindEvtIoDeviceControl;

NTSTATUS DisplayBindCreateControlDevice(_In_ WDFDRIVER Driver);
VOID DisplayBindResetTargetsUnlocked(VOID);
VOID DisplayBindApplyBindingUnlocked(_In_ const ZIYEASTER_DISPLAYBIND_SET_BINDING* Request);
