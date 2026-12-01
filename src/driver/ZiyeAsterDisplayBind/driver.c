/*++
  ZiyeAsterDisplayBind - Phase 2 control-plane skeleton.

  Software-only KMDF control device (NOT a display filter / present hook).
  CAP_PRESENT_PATH is intentionally unset until Phase 3.

  Hard rules (same machine lessons as HID filter):
  - No filesystem/registry I/O in DriverEntry.
  - Control device failure fails DriverEntry (this driver has no other purpose).
--*/

#include "driver.h"
#include <wdmsec.h>

DISPLAYBIND_STATE g_DisplayBind;

#ifdef ALLOC_PRAGMA
#pragma alloc_text(INIT, DriverEntry)
#pragma alloc_text(PAGE, DisplayBindEvtDriverUnload)
#pragma alloc_text(PAGE, DisplayBindEvtDriverContextCleanup)
#pragma alloc_text(PAGE, DisplayBindCreateControlDevice)
#endif

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_ PUNICODE_STRING RegistryPath
)
{
    WDF_DRIVER_CONFIG config;
    NTSTATUS status;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDFDRIVER driver;

    RtlZeroMemory(&g_DisplayBind, sizeof(g_DisplayBind));
    KeInitializeSpinLock(&g_DisplayBind.Lock);
    DisplayBindResetTargetsUnlocked();

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.EvtCleanupCallback = DisplayBindEvtDriverContextCleanup;

    /* Non-PnP software driver: no EvtDeviceAdd; unload is required. */
    WDF_DRIVER_CONFIG_INIT(&config, WDF_NO_EVENT_CALLBACK);
    config.DriverInitFlags |= WdfDriverInitNonPnpDriver;
    config.EvtDriverUnload = DisplayBindEvtDriverUnload;

    status = WdfDriverCreate(DriverObject,
                             RegistryPath,
                             &attributes,
                             &config,
                             &driver);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = DisplayBindCreateControlDevice(driver);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    return STATUS_SUCCESS;
}

VOID
DisplayBindEvtDriverUnload(
    _In_ WDFDRIVER Driver
)
{
    UNREFERENCED_PARAMETER(Driver);
    PAGED_CODE();

    if (g_DisplayBind.ControlDevice != NULL) {
        WdfObjectDelete(g_DisplayBind.ControlDevice);
        g_DisplayBind.ControlDevice = NULL;
    }
}

VOID
DisplayBindEvtDriverContextCleanup(
    _In_ WDFOBJECT DriverObject
)
{
    UNREFERENCED_PARAMETER(DriverObject);
    PAGED_CODE();
}

VOID
DisplayBindResetTargetsUnlocked(VOID)
{
    RtlZeroMemory(&g_DisplayBind.Targets, sizeof(g_DisplayBind.Targets));
    g_DisplayBind.Targets.Count = 0;
    g_DisplayBind.BindingEnabled = FALSE;
    RtlZeroMemory(&g_DisplayBind.Binding, sizeof(g_DisplayBind.Binding));
}

VOID
DisplayBindApplyBindingUnlocked(
    _In_ const ZIYEASTER_DISPLAYBIND_SET_BINDING* Request
)
{
    ZIYEASTER_DISPLAYBIND_TARGET* t0;
    ZIYEASTER_DISPLAYBIND_TARGET* t1;

    RtlZeroMemory(&g_DisplayBind.Targets, sizeof(g_DisplayBind.Targets));
    g_DisplayBind.Targets.Count = 2;

    t0 = &g_DisplayBind.Targets.Targets[0];
    t1 = &g_DisplayBind.Targets.Targets[1];

    t0->TargetId = 0;
    t0->Connected = 1;
    t0->SeatId = 1;
    t0->SessionId = Request->Seat1SessionId;
    RtlCopyMemory(
        t0->GdiDeviceName,
        Request->Seat1GdiName,
        sizeof(t0->GdiDeviceName));

    t1->TargetId = 1;
    t1->Connected = 1;
    t1->SeatId = 2;
    t1->SessionId = Request->Seat2SessionId;
    RtlCopyMemory(
        t1->GdiDeviceName,
        Request->Seat2GdiName,
        sizeof(t1->GdiDeviceName));

    g_DisplayBind.Binding = *Request;
    g_DisplayBind.BindingEnabled = Request->Enabled ? TRUE : FALSE;
}

NTSTATUS
DisplayBindCreateControlDevice(
    _In_ WDFDRIVER Driver
)
{
    PWDFDEVICE_INIT deviceInit;
    NTSTATUS status;
    WDFDEVICE controlDevice;
    WDF_IO_QUEUE_CONFIG queueConfig;
    UNICODE_STRING deviceName;
    UNICODE_STRING symlink;

    PAGED_CODE();

    deviceInit = WdfControlDeviceInitAllocate(
        Driver,
        &SDDL_DEVOBJ_SYS_ALL_ADM_ALL);
    if (deviceInit == NULL) {
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    RtlInitUnicodeString(&deviceName, ZIYEASTER_DISPLAYBIND_DEVICE_NAME_KERNEL);
    status = WdfDeviceInitAssignName(deviceInit, &deviceName);
    if (!NT_SUCCESS(status)) {
        WdfDeviceInitFree(deviceInit);
        return status;
    }

    WdfDeviceInitSetDeviceType(deviceInit, FILE_DEVICE_UNKNOWN);
    WdfDeviceInitSetExclusive(deviceInit, FALSE);

    status = WdfDeviceCreate(&deviceInit, WDF_NO_OBJECT_ATTRIBUTES, &controlDevice);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    RtlInitUnicodeString(&symlink, ZIYEASTER_DISPLAYBIND_SYMLINK_NAME);
    status = WdfDeviceCreateSymbolicLink(controlDevice, &symlink);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(controlDevice);
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = DisplayBindEvtIoDeviceControl;
    status = WdfIoQueueCreate(controlDevice,
                              &queueConfig,
                              WDF_NO_OBJECT_ATTRIBUTES,
                              WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(controlDevice);
        return status;
    }

    WdfControlFinishInitializing(controlDevice);
    g_DisplayBind.ControlDevice = controlDevice;
    return STATUS_SUCCESS;
}

VOID
DisplayBindEvtIoDeviceControl(
    _In_ WDFQUEUE Queue,
    _In_ WDFREQUEST Request,
    _In_ size_t OutputBufferLength,
    _In_ size_t InputBufferLength,
    _In_ ULONG IoControlCode
)
{
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    size_t info = 0;
    PVOID inBuf = NULL;
    PVOID outBuf = NULL;
    KIRQL oldIrql;

    UNREFERENCED_PARAMETER(Queue);

    switch (IoControlCode) {
    case IOCTL_ZIYEASTER_DISPLAYBIND_GET_VERSION:
    {
        PZIYEASTER_DISPLAYBIND_VERSION ver;
        if (OutputBufferLength < sizeof(ZIYEASTER_DISPLAYBIND_VERSION)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(ZIYEASTER_DISPLAYBIND_VERSION),
            &outBuf,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }
        ver = (PZIYEASTER_DISPLAYBIND_VERSION)outBuf;
        ver->Major = ZIYEASTER_DISPLAYBIND_VERSION_MAJOR;
        ver->Minor = ZIYEASTER_DISPLAYBIND_VERSION_MINOR;
        /* Phase 2: control plane only. Present path comes in Phase 3. */
        ver->Capabilities = ZIYEASTER_DISPLAYBIND_CAP_CONTROL_PLANE;
        info = sizeof(ZIYEASTER_DISPLAYBIND_VERSION);
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_ZIYEASTER_DISPLAYBIND_GET_TARGETS:
    {
        PZIYEASTER_DISPLAYBIND_TARGETS targets;
        if (OutputBufferLength < sizeof(ZIYEASTER_DISPLAYBIND_TARGETS)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(ZIYEASTER_DISPLAYBIND_TARGETS),
            &outBuf,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }
        targets = (PZIYEASTER_DISPLAYBIND_TARGETS)outBuf;
        KeAcquireSpinLock(&g_DisplayBind.Lock, &oldIrql);
        *targets = g_DisplayBind.Targets;
        KeReleaseSpinLock(&g_DisplayBind.Lock, oldIrql);
        info = sizeof(ZIYEASTER_DISPLAYBIND_TARGETS);
        status = STATUS_SUCCESS;
        break;
    }

    case IOCTL_ZIYEASTER_DISPLAYBIND_SET_BINDING:
    {
        PZIYEASTER_DISPLAYBIND_SET_BINDING reqPtr;
        ZIYEASTER_DISPLAYBIND_SET_BINDING reqCopy;
        PZIYEASTER_DISPLAYBIND_SET_BINDING_RESULT result;
        if (InputBufferLength < sizeof(ZIYEASTER_DISPLAYBIND_SET_BINDING) ||
            OutputBufferLength < sizeof(ZIYEASTER_DISPLAYBIND_SET_BINDING_RESULT)) {
            status = STATUS_BUFFER_TOO_SMALL;
            break;
        }
        status = WdfRequestRetrieveInputBuffer(
            Request,
            sizeof(ZIYEASTER_DISPLAYBIND_SET_BINDING),
            &inBuf,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }

        /* METHOD_BUFFERED: in/out share one system buffer. Copy input first. */
        reqPtr = (PZIYEASTER_DISPLAYBIND_SET_BINDING)inBuf;
        reqCopy = *reqPtr;

        status = WdfRequestRetrieveOutputBuffer(
            Request,
            sizeof(ZIYEASTER_DISPLAYBIND_SET_BINDING_RESULT),
            &outBuf,
            NULL);
        if (!NT_SUCCESS(status)) {
            break;
        }

        result = (PZIYEASTER_DISPLAYBIND_SET_BINDING_RESULT)outBuf;
        RtlZeroMemory(result, sizeof(*result));

        if (reqCopy.Enabled) {
            if (reqCopy.Seat2SessionId == 0) {
                status = STATUS_INVALID_PARAMETER;
                result->DetailNtStatus = (ULONG)STATUS_INVALID_PARAMETER;
                info = sizeof(*result);
                break;
            }

            KeAcquireSpinLock(&g_DisplayBind.Lock, &oldIrql);
            DisplayBindApplyBindingUnlocked(&reqCopy);
            KeReleaseSpinLock(&g_DisplayBind.Lock, oldIrql);

            /* Phase 2: record only; do not claim present ownership. */
            result->PresentActive = 0;
            result->DetailNtStatus = (ULONG)STATUS_SUCCESS;
            info = sizeof(*result);
            status = STATUS_SUCCESS;
        } else {
            KeAcquireSpinLock(&g_DisplayBind.Lock, &oldIrql);
            DisplayBindResetTargetsUnlocked();
            KeReleaseSpinLock(&g_DisplayBind.Lock, oldIrql);
            result->PresentActive = 0;
            result->DetailNtStatus = (ULONG)STATUS_SUCCESS;
            info = sizeof(*result);
            status = STATUS_SUCCESS;
        }
        break;
    }

    case IOCTL_ZIYEASTER_DISPLAYBIND_CLEAR_BINDING:
    {
        KeAcquireSpinLock(&g_DisplayBind.Lock, &oldIrql);
        DisplayBindResetTargetsUnlocked();
        KeReleaseSpinLock(&g_DisplayBind.Lock, oldIrql);
        status = STATUS_SUCCESS;
        info = 0;
        break;
    }

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, info);
}
