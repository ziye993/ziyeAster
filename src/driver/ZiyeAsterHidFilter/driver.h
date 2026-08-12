#pragma once

#include <ntddk.h>
#include <wdf.h>
#include "../../common/ZiyeAsterProtocol.h"

/* Minimal copies of kbd/mou class connect types (avoid fragile shared-header deps). */
#ifndef IOCTL_INTERNAL_KEYBOARD_CONNECT
#define IOCTL_INTERNAL_KEYBOARD_CONNECT CTL_CODE(FILE_DEVICE_KEYBOARD, 0x0080, METHOD_NEITHER, FILE_ANY_ACCESS)
#endif
#ifndef IOCTL_INTERNAL_MOUSE_CONNECT
#define IOCTL_INTERNAL_MOUSE_CONNECT    CTL_CODE(FILE_DEVICE_MOUSE, 0x0080, METHOD_NEITHER, FILE_ANY_ACCESS)
#endif

typedef struct _ZIYE_CONNECT_DATA {
    PDEVICE_OBJECT ClassDeviceObject;
    PVOID ClassService;
} ZIYE_CONNECT_DATA, *PZIYE_CONNECT_DATA;

typedef VOID (*ZIYE_SERVICE_CALLBACK)(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PVOID InputDataStart,
    _In_ PVOID InputDataEnd,
    _Inout_ PULONG InputDataConsumed
);

typedef struct _ZIYE_KEYBOARD_INPUT_DATA {
    USHORT UnitId;
    USHORT MakeCode;
    USHORT Flags;
    USHORT Reserved;
    ULONG ExtraInformation;
} ZIYE_KEYBOARD_INPUT_DATA, *PZIYE_KEYBOARD_INPUT_DATA;

typedef struct _ZIYE_MOUSE_INPUT_DATA {
    USHORT UnitId;
    USHORT Flags;
    USHORT ButtonFlags;
    USHORT ButtonData;
    ULONG RawButtons;
    LONG LastX;
    LONG LastY;
    ULONG ExtraInformation;
} ZIYE_MOUSE_INPUT_DATA, *PZIYE_MOUSE_INPUT_DATA;

#define ZIYEASTER_POOL_TAG 'AzYZ'
#define ZIYEASTER_INPUT_QUEUE_CAPACITY 64

typedef struct _DEVICE_CONTEXT {
    BOOLEAN IsControlDevice;
    UCHAR SeatId;
    UCHAR DeviceKind;
    WCHAR InstanceId[ZIYEASTER_INSTANCE_ID_CHARS];
    USHORT InstanceIdChars; /* length without NUL */
    BOOLEAN HasInstanceId;
    UCHAR InstanceIdSha256[ZIYEASTER_INSTANCE_HASH_BYTES]; /* unused legacy */
    BOOLEAN HasInstanceHash;
    KSPIN_LOCK InstanceLock;
    ZIYE_CONNECT_DATA UpperConnectData;
    BOOLEAN ConnectDataValid;
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, DeviceGetContext);

typedef struct _FILTER_GLOBAL {
    WDFDEVICE ControlDevice;
    ZIYEASTER_POLICY Policy;
    KSPIN_LOCK PolicyLock;
    KSPIN_LOCK QueueLock;
    ZIYEASTER_INPUT_EVENT Queue[ZIYEASTER_INPUT_QUEUE_CAPACITY];
    ULONG QueueHead;
    ULONG QueueTail;
    ULONG QueueCount;
    ULONG FilterDeviceCount;
    ULONG ConnectHookedCount;
    ULONG DivertEnqueueCount;
    ULONG PassthroughCount;
    ULONG LookupMissCount;
} FILTER_GLOBAL;

extern FILTER_GLOBAL g_Filter;

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD ZiyeAsterEvtDeviceAdd;
EVT_WDF_OBJECT_CONTEXT_CLEANUP ZiyeAsterEvtDriverContextCleanup;
EVT_WDF_IO_QUEUE_IO_DEFAULT ZiyeAsterEvtIoDefault;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL ZiyeAsterEvtIoDeviceControl;
EVT_WDF_IO_QUEUE_IO_INTERNAL_DEVICE_CONTROL ZiyeAsterEvtIoInternalDeviceControl;
EVT_WDF_IO_QUEUE_IO_READ ZiyeAsterEvtIoRead;

NTSTATUS ZiyeAsterCreateControlDevice(_In_ WDFDRIVER Driver);
VOID ZiyeAsterSetControlDevice(_In_ WDFDEVICE Device);
VOID ZiyeAsterCaptureInstanceHash(_In_ WDFDEVICE Device);
VOID ZiyeAsterGetStats(_Out_ ZIYEASTER_STATS* Stats);
UCHAR ZiyeAsterLookupSeatForDevice(_In_ PDEVICE_CONTEXT DeviceContext);
NTSTATUS ZiyeAsterEnqueueInput(
    _In_ UCHAR SeatId,
    _In_ UCHAR DeviceKind,
    _In_reads_bytes_(ZIYEASTER_INSTANCE_HASH_BYTES) const UCHAR* InstanceHash,
    _In_reads_bytes_(ReportLength) const UCHAR* Report,
    _In_ ULONG ReportLength
);
NTSTATUS ZiyeAsterDequeueInput(_Out_ ZIYEASTER_INPUT_EVENT* Event);
VOID ZiyeAsterSetPolicy(_In_ const ZIYEASTER_POLICY* Policy);
VOID ZiyeAsterGetPolicy(_Out_ ZIYEASTER_POLICY* Policy);
BOOLEAN ZiyeAsterIsEnabled(VOID);
VOID ZiyeAsterForwardRequest(_In_ WDFREQUEST Request, _In_ WDFDEVICE Device);
NTSTATUS ZiyeAsterHandleConnectIoctl(
    _In_ WDFDEVICE Device,
    _In_ WDFREQUEST Request,
    _In_ ULONG IoControlCode
);
