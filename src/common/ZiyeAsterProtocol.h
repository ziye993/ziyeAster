/*++
  Shared user-mode / kernel-mode protocol for ZiyeAster.
--*/

#pragma once

#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <windows.h>
#include <winioctl.h>
#endif

#define ZIYEASTER_DEVICE_NAME_KERNEL L"\\Device\\ZiyeAsterControl"
#define ZIYEASTER_SYMLINK_NAME       L"\\DosDevices\\ZiyeAsterControl"
#define ZIYEASTER_USER_PATH          L"\\\\.\\ZiyeAsterControl"

#define ZIYEASTER_VERSION_MAJOR 0
#define ZIYEASTER_VERSION_MINOR 3

#define ZIYEASTER_MAX_DEVICE_MAPPINGS 64
#define ZIYEASTER_INSTANCE_HASH_BYTES 32
/* Max chars of instance id stored in policy (excluding trailing NUL). */
#define ZIYEASTER_INSTANCE_ID_CHARS 190

#define ZIYEASTER_SEAT_UNASSIGNED 0
#define ZIYEASTER_SEAT_1          1
#define ZIYEASTER_SEAT_2          2

#define ZIYEASTER_DEVICE_TYPE 0x8371

#define IOCTL_ZIYEASTER_GET_VERSION \
    CTL_CODE(ZIYEASTER_DEVICE_TYPE, 0x800, METHOD_BUFFERED, FILE_ANY_ACCESS)

#define IOCTL_ZIYEASTER_SET_POLICY \
    CTL_CODE(ZIYEASTER_DEVICE_TYPE, 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS)

#define IOCTL_ZIYEASTER_GET_POLICY \
    CTL_CODE(ZIYEASTER_DEVICE_TYPE, 0x802, METHOD_BUFFERED, FILE_ANY_ACCESS)

#define IOCTL_ZIYEASTER_DEQUEUE_INPUT \
    CTL_CODE(ZIYEASTER_DEVICE_TYPE, 0x803, METHOD_BUFFERED, FILE_ANY_ACCESS)

#define IOCTL_ZIYEASTER_GET_STATS \
    CTL_CODE(ZIYEASTER_DEVICE_TYPE, 0x804, METHOD_BUFFERED, FILE_ANY_ACCESS)

#pragma pack(push, 1)

typedef struct _ZIYEASTER_VERSION {
    ULONG Major;
    ULONG Minor;
} ZIYEASTER_VERSION, *PZIYEASTER_VERSION;

typedef struct _ZIYEASTER_DEVICE_MAPPING {
    /* Uppercase instance id, NUL-padded. Matched case-insensitively in driver. */
    WCHAR InstanceId[ZIYEASTER_INSTANCE_ID_CHARS];
    UCHAR SeatId;      /* 1 or 2 */
    UCHAR DeviceKind;  /* 1=keyboard 2=mouse */
    UCHAR Reserved[2];
} ZIYEASTER_DEVICE_MAPPING, *PZIYEASTER_DEVICE_MAPPING;

typedef struct _ZIYEASTER_POLICY {
    UCHAR Enabled; /* 0/1 */
    UCHAR Reserved[3];
    ULONG MappingCount;
    ZIYEASTER_DEVICE_MAPPING Mappings[ZIYEASTER_MAX_DEVICE_MAPPINGS];
} ZIYEASTER_POLICY, *PZIYEASTER_POLICY;

typedef struct _ZIYEASTER_INPUT_EVENT {
    ULONG Size;          /* total bytes of this struct including Report[] */
    UCHAR SeatId;
    UCHAR DeviceKind;
    UCHAR Reserved[2];
    ULONG ReportLength;
    UCHAR InstanceIdSha256[ZIYEASTER_INSTANCE_HASH_BYTES]; /* legacy; may be zero */
    UCHAR Report[64];    /* truncated class packet if longer */
} ZIYEASTER_INPUT_EVENT, *PZIYEASTER_INPUT_EVENT;

typedef struct _ZIYEASTER_STATS {
    ULONG FilterDeviceCount;
    ULONG ConnectHookedCount;
    ULONG DivertEnqueueCount;
    ULONG PassthroughCount;
    ULONG LookupMissCount;
    UCHAR PolicyEnabled;
    UCHAR Reserved[3];
    ULONG MappingCount;
} ZIYEASTER_STATS, *PZIYEASTER_STATS;

#pragma pack(pop)
