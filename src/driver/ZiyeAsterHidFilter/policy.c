#include "driver.h"
#include <initguid.h>
#include <devpkey.h>

#ifndef min
#define min(a,b) (((a) < (b)) ? (a) : (b))
#endif

static VOID
ZiyeAsterUpcaseCopyInstanceId(
    _In_reads_(SrcChars) const WCHAR* Src,
    _In_ SIZE_T SrcChars,
    _Out_writes_(ZIYEASTER_INSTANCE_ID_CHARS) WCHAR* Dst,
    _Out_ PUSHORT OutChars
)
{
    SIZE_T i;
    SIZE_T n = SrcChars;
    if (n > ZIYEASTER_INSTANCE_ID_CHARS - 1) {
        n = ZIYEASTER_INSTANCE_ID_CHARS - 1;
    }

    RtlZeroMemory(Dst, sizeof(WCHAR) * ZIYEASTER_INSTANCE_ID_CHARS);
    for (i = 0; i < n; ++i) {
        WCHAR ch = Src[i];
        if (ch == 0) {
            break;
        }
        if (ch >= L'a' && ch <= L'z') {
            ch = (WCHAR)(ch - (L'a' - L'A'));
        }
        Dst[i] = ch;
    }
    *OutChars = (USHORT)i;
}

static BOOLEAN
ZiyeAsterInstanceIdsEqual(
    _In_reads_(AChars) const WCHAR* A,
    _In_ USHORT AChars,
    _In_reads_(BChars) const WCHAR* B,
    _In_ USHORT BChars
)
{
    USHORT i;
    if (AChars != BChars || AChars == 0) {
        return FALSE;
    }
    for (i = 0; i < AChars; ++i) {
        WCHAR ca = A[i];
        WCHAR cb = B[i];
        if (ca >= L'a' && ca <= L'z') {
            ca = (WCHAR)(ca - (L'a' - L'A'));
        }
        if (cb >= L'a' && cb <= L'z') {
            cb = (WCHAR)(cb - (L'a' - L'A'));
        }
        if (ca != cb) {
            return FALSE;
        }
    }
    return TRUE;
}

static BOOLEAN
ZiyeAsterVidPidPrefixEqual(
    _In_reads_(AChars) const WCHAR* A,
    _In_ USHORT AChars,
    _In_reads_(BChars) const WCHAR* B,
    _In_ USHORT BChars
)
{
    /* Match HID\VID_XXXX&PID_YYYY prefix (19 chars) so sibling collections share seat. */
    const USHORT prefixLen = 19; /* HID\VID_XXXX&PID_YYYY */
    USHORT i;
    if (AChars < prefixLen || BChars < prefixLen) {
        return FALSE;
    }
    if (!(A[0] == L'H' && A[1] == L'I' && A[2] == L'D' && A[3] == L'\\')) {
        return FALSE;
    }
    if (!(B[0] == L'H' && B[1] == L'I' && B[2] == L'D' && B[3] == L'\\')) {
        return FALSE;
    }
    for (i = 0; i < prefixLen; ++i) {
        WCHAR ca = A[i];
        WCHAR cb = B[i];
        if (ca >= L'a' && ca <= L'z') {
            ca = (WCHAR)(ca - (L'a' - L'A'));
        }
        if (cb >= L'a' && cb <= L'z') {
            cb = (WCHAR)(cb - (L'a' - L'A'));
        }
        if (ca != cb) {
            return FALSE;
        }
    }
    return TRUE;
}

static USHORT
ZiyeAsterWcsLenLimited(
    _In_reads_(MaxChars) const WCHAR* S,
    _In_ USHORT MaxChars
)
{
    USHORT i;
    for (i = 0; i < MaxChars; ++i) {
        if (S[i] == 0) {
            return i;
        }
    }
    return MaxChars;
}

VOID
ZiyeAsterCaptureInstanceHash(
    _In_ WDFDEVICE Device
)
{
    NTSTATUS status;
    WDF_DEVICE_PROPERTY_DATA propertyData;
    DEVPROPTYPE propType = 0;
    WDFMEMORY memory = NULL;
    PDEVICE_CONTEXT ctx = DeviceGetContext(Device);
    PVOID buffer;
    size_t bufferSize = 0;

    ctx->HasInstanceId = FALSE;
    ctx->HasInstanceHash = FALSE;
    ctx->InstanceIdChars = 0;
    RtlZeroMemory(ctx->InstanceId, sizeof(ctx->InstanceId));
    RtlZeroMemory(ctx->InstanceIdSha256, sizeof(ctx->InstanceIdSha256));

    WDF_DEVICE_PROPERTY_DATA_INIT(&propertyData, &DEVPKEY_Device_InstanceId);
    status = WdfDeviceAllocAndQueryPropertyEx(
        Device,
        &propertyData,
        NonPagedPoolNx,
        WDF_NO_OBJECT_ATTRIBUTES,
        &memory,
        &propType);

    if (!NT_SUCCESS(status) || memory == NULL) {
        return;
    }

    buffer = WdfMemoryGetBuffer(memory, &bufferSize);
    if (buffer == NULL || bufferSize < sizeof(WCHAR)) {
        WdfObjectDelete(memory);
        return;
    }

    ZiyeAsterUpcaseCopyInstanceId(
        (const WCHAR*)buffer,
        bufferSize / sizeof(WCHAR),
        ctx->InstanceId,
        &ctx->InstanceIdChars);
    ctx->HasInstanceId = (ctx->InstanceIdChars > 0);
    ctx->HasInstanceHash = ctx->HasInstanceId;

    InterlockedIncrement((volatile LONG*)&g_Filter.FilterDeviceCount);

    /* Heuristic kind from class GUID. */
    {
        WDF_DEVICE_PROPERTY_DATA classData;
        DEVPROPTYPE classPropType = 0;
        WDFMEMORY classMemory = NULL;
        GUID* classGuid;
        size_t classSize = 0;

        WDF_DEVICE_PROPERTY_DATA_INIT(&classData, &DEVPKEY_Device_ClassGuid);
        if (NT_SUCCESS(WdfDeviceAllocAndQueryPropertyEx(
                Device,
                &classData,
                NonPagedPoolNx,
                WDF_NO_OBJECT_ATTRIBUTES,
                &classMemory,
                &classPropType)) &&
            classMemory != NULL) {
            classGuid = (GUID*)WdfMemoryGetBuffer(classMemory, &classSize);
            if (classGuid != NULL && classSize >= sizeof(GUID)) {
                static const GUID GuidClassKeyboard =
                { 0x4d36e96b, 0xe325, 0x11ce, { 0xbf, 0xc1, 0x08, 0x00, 0x2b, 0xe1, 0x03, 0x18 } };
                static const GUID GuidClassMouse =
                { 0x4d36e96f, 0xe325, 0x11ce, { 0xbf, 0xc1, 0x08, 0x00, 0x2b, 0xe1, 0x03, 0x18 } };
                if (RtlEqualMemory(classGuid, &GuidClassKeyboard, sizeof(GUID))) {
                    ctx->DeviceKind = 1;
                } else if (RtlEqualMemory(classGuid, &GuidClassMouse, sizeof(GUID))) {
                    ctx->DeviceKind = 2;
                }
            }
            WdfObjectDelete(classMemory);
        }
    }

    WdfObjectDelete(memory);
}

UCHAR
ZiyeAsterLookupSeatForDevice(
    _In_ PDEVICE_CONTEXT DeviceContext
)
{
    KIRQL irql;
    ULONG i;
    UCHAR seat = ZIYEASTER_SEAT_1; /* unassigned defaults to seat 1 */
    UCHAR vidPidSeat = 0;
    BOOLEAN exact = FALSE;

    if (!DeviceContext->HasInstanceId || DeviceContext->InstanceIdChars == 0) {
        InterlockedIncrement((volatile LONG*)&g_Filter.LookupMissCount);
        return ZIYEASTER_SEAT_1;
    }

    KeAcquireSpinLock(&g_Filter.PolicyLock, &irql);
    for (i = 0; i < g_Filter.Policy.MappingCount && i < ZIYEASTER_MAX_DEVICE_MAPPINGS; ++i) {
        USHORT mapChars = ZiyeAsterWcsLenLimited(
            g_Filter.Policy.Mappings[i].InstanceId,
            ZIYEASTER_INSTANCE_ID_CHARS);

        if (ZiyeAsterInstanceIdsEqual(
                DeviceContext->InstanceId,
                DeviceContext->InstanceIdChars,
                g_Filter.Policy.Mappings[i].InstanceId,
                mapChars)) {
            seat = g_Filter.Policy.Mappings[i].SeatId;
            exact = TRUE;
            if (g_Filter.Policy.Mappings[i].DeviceKind != 0) {
                DeviceContext->DeviceKind = g_Filter.Policy.Mappings[i].DeviceKind;
            }
            break;
        }

        /* Sibling HID collections: same VID/PID => share seat (prefer seat 2). */
        if (vidPidSeat != ZIYEASTER_SEAT_2 &&
            ZiyeAsterVidPidPrefixEqual(
                DeviceContext->InstanceId,
                DeviceContext->InstanceIdChars,
                g_Filter.Policy.Mappings[i].InstanceId,
                mapChars)) {
            vidPidSeat = g_Filter.Policy.Mappings[i].SeatId;
        }
    }
    if (!exact) {
        if (vidPidSeat != 0) {
            seat = vidPidSeat;
        } else {
            InterlockedIncrement((volatile LONG*)&g_Filter.LookupMissCount);
        }
    }
    KeReleaseSpinLock(&g_Filter.PolicyLock, irql);
    return seat;
}

BOOLEAN
ZiyeAsterIsEnabled(VOID)
{
    KIRQL irql;
    BOOLEAN enabled;
    KeAcquireSpinLock(&g_Filter.PolicyLock, &irql);
    enabled = (g_Filter.Policy.Enabled != 0);
    KeReleaseSpinLock(&g_Filter.PolicyLock, irql);
    return enabled;
}

VOID
ZiyeAsterSetPolicy(
    _In_ const ZIYEASTER_POLICY* Policy
)
{
    KIRQL irql;
    ULONG i;

    KeAcquireSpinLock(&g_Filter.PolicyLock, &irql);
    RtlCopyMemory(&g_Filter.Policy, Policy, sizeof(ZIYEASTER_POLICY));
    if (g_Filter.Policy.MappingCount > ZIYEASTER_MAX_DEVICE_MAPPINGS) {
        g_Filter.Policy.MappingCount = ZIYEASTER_MAX_DEVICE_MAPPINGS;
    }
    /* Normalize mapping ids to uppercase in-place. */
    for (i = 0; i < g_Filter.Policy.MappingCount; ++i) {
        USHORT n = ZiyeAsterWcsLenLimited(
            g_Filter.Policy.Mappings[i].InstanceId,
            ZIYEASTER_INSTANCE_ID_CHARS);
        USHORT c;
        for (c = 0; c < n; ++c) {
            WCHAR ch = g_Filter.Policy.Mappings[i].InstanceId[c];
            if (ch >= L'a' && ch <= L'z') {
                g_Filter.Policy.Mappings[i].InstanceId[c] =
                    (WCHAR)(ch - (L'a' - L'A'));
            }
        }
    }
    KeReleaseSpinLock(&g_Filter.PolicyLock, irql);
}

VOID
ZiyeAsterGetPolicy(
    _Out_ ZIYEASTER_POLICY* Policy
)
{
    KIRQL irql;
    KeAcquireSpinLock(&g_Filter.PolicyLock, &irql);
    RtlCopyMemory(Policy, &g_Filter.Policy, sizeof(ZIYEASTER_POLICY));
    KeReleaseSpinLock(&g_Filter.PolicyLock, irql);
}

VOID
ZiyeAsterGetStats(
    _Out_ ZIYEASTER_STATS* Stats
)
{
    KIRQL irql;
    RtlZeroMemory(Stats, sizeof(*Stats));
    Stats->FilterDeviceCount = g_Filter.FilterDeviceCount;
    Stats->ConnectHookedCount = g_Filter.ConnectHookedCount;
    Stats->DivertEnqueueCount = g_Filter.DivertEnqueueCount;
    Stats->PassthroughCount = g_Filter.PassthroughCount;
    Stats->LookupMissCount = g_Filter.LookupMissCount;
    KeAcquireSpinLock(&g_Filter.PolicyLock, &irql);
    Stats->PolicyEnabled = g_Filter.Policy.Enabled;
    Stats->MappingCount = g_Filter.Policy.MappingCount;
    KeReleaseSpinLock(&g_Filter.PolicyLock, irql);
}

NTSTATUS
ZiyeAsterEnqueueInput(
    _In_ UCHAR SeatId,
    _In_ UCHAR DeviceKind,
    _In_reads_bytes_(ZIYEASTER_INSTANCE_HASH_BYTES) const UCHAR* InstanceHash,
    _In_reads_bytes_(ReportLength) const UCHAR* Report,
    _In_ ULONG ReportLength
)
{
    KIRQL irql;
    ZIYEASTER_INPUT_EVENT* slot;
    ULONG copyLen;

    KeAcquireSpinLock(&g_Filter.QueueLock, &irql);
    if (g_Filter.QueueCount >= ZIYEASTER_INPUT_QUEUE_CAPACITY) {
        g_Filter.QueueHead = (g_Filter.QueueHead + 1) % ZIYEASTER_INPUT_QUEUE_CAPACITY;
        g_Filter.QueueCount--;
    }

    slot = &g_Filter.Queue[g_Filter.QueueTail];
    RtlZeroMemory(slot, sizeof(*slot));
    copyLen = min(ReportLength, (ULONG)sizeof(slot->Report));
    slot->Size = sizeof(ZIYEASTER_INPUT_EVENT);
    slot->SeatId = SeatId;
    slot->DeviceKind = DeviceKind;
    slot->ReportLength = copyLen;
    if (InstanceHash != NULL) {
        RtlCopyMemory(slot->InstanceIdSha256, InstanceHash, ZIYEASTER_INSTANCE_HASH_BYTES);
    }
    if (copyLen > 0 && Report != NULL) {
        RtlCopyMemory(slot->Report, Report, copyLen);
    }

    g_Filter.QueueTail = (g_Filter.QueueTail + 1) % ZIYEASTER_INPUT_QUEUE_CAPACITY;
    g_Filter.QueueCount++;
    KeReleaseSpinLock(&g_Filter.QueueLock, irql);
    InterlockedIncrement((volatile LONG*)&g_Filter.DivertEnqueueCount);
    return STATUS_SUCCESS;
}

NTSTATUS
ZiyeAsterDequeueInput(
    _Out_ ZIYEASTER_INPUT_EVENT* Event
)
{
    KIRQL irql;
    NTSTATUS status = STATUS_NO_MORE_ENTRIES;

    KeAcquireSpinLock(&g_Filter.QueueLock, &irql);
    if (g_Filter.QueueCount > 0) {
        RtlCopyMemory(Event, &g_Filter.Queue[g_Filter.QueueHead], sizeof(*Event));
        g_Filter.QueueHead = (g_Filter.QueueHead + 1) % ZIYEASTER_INPUT_QUEUE_CAPACITY;
        g_Filter.QueueCount--;
        status = STATUS_SUCCESS;
    }
    KeReleaseSpinLock(&g_Filter.QueueLock, irql);
    return status;
}
