#include "driver.h"
#include "log.h"

static VOID
ZiyeAsterKeyboardServiceCallback(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PVOID InputDataStart,
    _In_ PVOID InputDataEnd,
    _Inout_ PULONG InputDataConsumed
);

static VOID
ZiyeAsterMouseServiceCallback(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PVOID InputDataStart,
    _In_ PVOID InputDataEnd,
    _Inout_ PULONG InputDataConsumed
);

static BOOLEAN
ZiyeAsterShouldDivert(
    _In_ PDEVICE_CONTEXT Ctx
)
{
    UCHAR seat;
    if (!ZiyeAsterIsEnabled()) {
        return FALSE;
    }
    seat = ZiyeAsterLookupSeatForDevice(Ctx);
    return (seat == ZIYEASTER_SEAT_2);
}

NTSTATUS
ZiyeAsterHandleConnectIoctl(
    _In_ WDFDEVICE Device,
    _In_ WDFREQUEST Request,
    _In_ ULONG IoControlCode
)
{
    NTSTATUS status;
    size_t length = 0;
    PZIYE_CONNECT_DATA connectData = NULL;
    PDEVICE_CONTEXT ctx = DeviceGetContext(Device);

    status = WdfRequestRetrieveInputBuffer(
        Request,
        sizeof(ZIYE_CONNECT_DATA),
        (PVOID*)&connectData,
        &length);
    if (!NT_SUCCESS(status) || connectData == NULL) {
        return status;
    }

    ctx->UpperConnectData = *connectData;
    ctx->ConnectDataValid = TRUE;
    InterlockedIncrement((volatile LONG*)&g_Filter.ConnectHookedCount);

    if (IoControlCode == IOCTL_INTERNAL_KEYBOARD_CONNECT) {
        ctx->DeviceKind = 1;
        connectData->ClassDeviceObject = WdfDeviceWdmGetDeviceObject(Device);
        connectData->ClassService = (PVOID)ZiyeAsterKeyboardServiceCallback;
    } else if (IoControlCode == IOCTL_INTERNAL_MOUSE_CONNECT) {
        ctx->DeviceKind = 2;
        connectData->ClassDeviceObject = WdfDeviceWdmGetDeviceObject(Device);
        connectData->ClassService = (PVOID)ZiyeAsterMouseServiceCallback;
    }

    return STATUS_SUCCESS;
}

static VOID
ZiyeAsterKeyboardServiceCallback(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PVOID InputDataStart,
    _In_ PVOID InputDataEnd,
    _Inout_ PULONG InputDataConsumed
)
{
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    PZIYE_KEYBOARD_INPUT_DATA start = (PZIYE_KEYBOARD_INPUT_DATA)InputDataStart;
    PZIYE_KEYBOARD_INPUT_DATA end = (PZIYE_KEYBOARD_INPUT_DATA)InputDataEnd;
    ULONG packets;
    ULONG i;

    device = WdfWdmDeviceGetWdfDeviceHandle(DeviceObject);
    if (device == NULL) {
        return;
    }
    ctx = DeviceGetContext(device);
    packets = (ULONG)(end - start);

    if (packets > 0 && ZiyeAsterShouldDivert(ctx)) {
        for (i = 0; i < packets; ++i) {
            ZiyeAsterEnqueueInput(
                ZIYEASTER_SEAT_2,
                1,
                ctx->InstanceIdSha256,
                (const UCHAR*)&start[i],
                (ULONG)sizeof(ZIYE_KEYBOARD_INPUT_DATA));
        }
        if (InputDataConsumed != NULL) {
            *InputDataConsumed = packets;
        }
        return;
    }

    /* Also count keyboard passthrough */
    if (ctx->ConnectDataValid && ctx->UpperConnectData.ClassService != NULL) {
        InterlockedIncrement((volatile LONG*)&g_Filter.PassthroughCount);
        ((ZIYE_SERVICE_CALLBACK)(ULONG_PTR)ctx->UpperConnectData.ClassService)(
            ctx->UpperConnectData.ClassDeviceObject,
            InputDataStart,
            InputDataEnd,
            InputDataConsumed);
    }
}

static VOID
ZiyeAsterMouseServiceCallback(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PVOID InputDataStart,
    _In_ PVOID InputDataEnd,
    _Inout_ PULONG InputDataConsumed
)
{
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    PZIYE_MOUSE_INPUT_DATA start = (PZIYE_MOUSE_INPUT_DATA)InputDataStart;
    PZIYE_MOUSE_INPUT_DATA end = (PZIYE_MOUSE_INPUT_DATA)InputDataEnd;
    ULONG packets;
    ULONG i;

    device = WdfWdmDeviceGetWdfDeviceHandle(DeviceObject);
    if (device == NULL) {
        return;
    }
    ctx = DeviceGetContext(device);
    packets = (ULONG)(end - start);

    if (packets > 0 && ZiyeAsterShouldDivert(ctx)) {
        for (i = 0; i < packets; ++i) {
            ZiyeAsterEnqueueInput(
                ZIYEASTER_SEAT_2,
                2,
                ctx->InstanceIdSha256,
                (const UCHAR*)&start[i],
                (ULONG)sizeof(ZIYE_MOUSE_INPUT_DATA));
        }
        if (InputDataConsumed != NULL) {
            *InputDataConsumed = packets;
        }
        return;
    }

    if (ctx->ConnectDataValid && ctx->UpperConnectData.ClassService != NULL) {
        InterlockedIncrement((volatile LONG*)&g_Filter.PassthroughCount);
        ((ZIYE_SERVICE_CALLBACK)(ULONG_PTR)ctx->UpperConnectData.ClassService)(
            ctx->UpperConnectData.ClassDeviceObject,
            InputDataStart,
            InputDataEnd,
            InputDataConsumed);
    }
}
