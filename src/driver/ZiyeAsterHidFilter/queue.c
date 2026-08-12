#include "driver.h"
#include "log.h"

VOID
ZiyeAsterForwardRequest(
    _In_ WDFREQUEST Request,
    _In_ WDFDEVICE Device
)
{
    WDFIOTARGET target = WdfDeviceGetIoTarget(Device);
    WDF_REQUEST_SEND_OPTIONS options;
    NTSTATUS status;

    WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SEND_AND_FORGET);
    WdfRequestFormatRequestUsingCurrentType(Request);
    if (!WdfRequestSend(Request, target, &options)) {
        status = WdfRequestGetStatus(Request);
        if (KeGetCurrentIrql() <= PASSIVE_LEVEL) {
            ZiyeAsterLogStatus("ForwardRequest Send failed", status);
        }
        WdfRequestComplete(Request, status);
    }
}

VOID
ZiyeAsterEvtIoDefault(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PDEVICE_CONTEXT ctx = DeviceGetContext(device);

    if (ctx->IsControlDevice) {
        WdfRequestComplete(Request, STATUS_INVALID_DEVICE_REQUEST);
        return;
    }

    ZiyeAsterForwardRequest(Request, device);
}

VOID
ZiyeAsterEvtIoInternalDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    NTSTATUS status;

    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    /*
     * Hook class CONNECT so we see real keyboard/mouse packets.
     * IRP_MJ_READ alone is unreliable (especially for mice).
     */
    if (IoControlCode == IOCTL_INTERNAL_KEYBOARD_CONNECT ||
        IoControlCode == IOCTL_INTERNAL_MOUSE_CONNECT) {
        status = ZiyeAsterHandleConnectIoctl(device, Request, IoControlCode);
        if (!NT_SUCCESS(status)) {
            WdfRequestComplete(Request, status);
            return;
        }
    }

    ZiyeAsterForwardRequest(Request, device);
}

/* Legacy READ completion removed - see CONNECT callbacks in connect.c. */

VOID
ZiyeAsterEvtIoRead(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t Length
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PDEVICE_CONTEXT ctx = DeviceGetContext(device);

    UNREFERENCED_PARAMETER(Length);

    if (ctx->IsControlDevice) {
        WdfRequestComplete(Request, STATUS_INVALID_DEVICE_REQUEST);
        return;
    }

    /* Isolation is via CONNECT callbacks, not READ completion. */
    ZiyeAsterForwardRequest(Request, device);
}

VOID
ZiyeAsterEvtIoDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PDEVICE_CONTEXT ctx = DeviceGetContext(device);
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    size_t bytesReturned = 0;
    PVOID buffer = NULL;
    size_t bufferSize = 0;

    if (!ctx->IsControlDevice) {
        ZiyeAsterForwardRequest(Request, device);
        return;
    }

    UNREFERENCED_PARAMETER(Queue);

    switch (IoControlCode) {
    case IOCTL_ZIYEASTER_GET_VERSION:
        if (OutputBufferLength < sizeof(ZIYEASTER_VERSION)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ZIYEASTER_VERSION), &buffer, &bufferSize);
        if (NT_SUCCESS(status)) {
            PZIYEASTER_VERSION ver = (PZIYEASTER_VERSION)buffer;
            ver->Major = ZIYEASTER_VERSION_MAJOR;
            ver->Minor = ZIYEASTER_VERSION_MINOR;
            bytesReturned = sizeof(ZIYEASTER_VERSION);
        }
        break;

    case IOCTL_ZIYEASTER_SET_POLICY:
        if (InputBufferLength < sizeof(ZIYEASTER_POLICY)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveInputBuffer(Request, sizeof(ZIYEASTER_POLICY), &buffer, &bufferSize);
        if (NT_SUCCESS(status)) {
            ZiyeAsterSetPolicy((const ZIYEASTER_POLICY*)buffer);
            bytesReturned = 0;
        }
        break;

    case IOCTL_ZIYEASTER_GET_POLICY:
        if (OutputBufferLength < sizeof(ZIYEASTER_POLICY)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ZIYEASTER_POLICY), &buffer, &bufferSize);
        if (NT_SUCCESS(status)) {
            ZiyeAsterGetPolicy((PZIYEASTER_POLICY)buffer);
            bytesReturned = sizeof(ZIYEASTER_POLICY);
        }
        break;

    case IOCTL_ZIYEASTER_DEQUEUE_INPUT:
        if (OutputBufferLength < sizeof(ZIYEASTER_INPUT_EVENT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ZIYEASTER_INPUT_EVENT), &buffer, &bufferSize);
        if (NT_SUCCESS(status)) {
            status = ZiyeAsterDequeueInput((PZIYEASTER_INPUT_EVENT)buffer);
            if (NT_SUCCESS(status)) {
                bytesReturned = sizeof(ZIYEASTER_INPUT_EVENT);
            }
        }
        break;

    case IOCTL_ZIYEASTER_GET_STATS:
        if (OutputBufferLength < sizeof(ZIYEASTER_STATS)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ZIYEASTER_STATS), &buffer, &bufferSize);
        if (NT_SUCCESS(status)) {
            ZiyeAsterGetStats((PZIYEASTER_STATS)buffer);
            bytesReturned = sizeof(ZIYEASTER_STATS);
        }
        break;

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, bytesReturned);
}
