/*++
  ZiyeAsterHidFilter - minimal KMDF upper filter, default passthrough.

  Hard rules learned on this machine:
  - Never fail EvtDeviceAdd after attaching as kbd/mou UpperFilter.
  - Never do filesystem/registry I/O from DriverEntry or EvtDeviceAdd (boot hang).
  - Filter FDOs: NO I/O queue => KMDF auto-forwards all IRPs.
  - Control device is optional; failure must not fail DriverEntry.
--*/

#include "driver.h"
#include "log.h"
#include <wdmsec.h>

FILTER_GLOBAL g_Filter;

#ifdef ALLOC_PRAGMA
#pragma alloc_text(INIT, DriverEntry)
#pragma alloc_text(PAGE, ZiyeAsterEvtDeviceAdd)
#pragma alloc_text(PAGE, ZiyeAsterEvtDriverContextCleanup)
#pragma alloc_text(PAGE, ZiyeAsterCreateControlDevice)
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

    ZiyeAsterLogInit();
    ZiyeAsterLog("DriverEntry begin");

    RtlZeroMemory(&g_Filter, sizeof(g_Filter));
    KeInitializeSpinLock(&g_Filter.PolicyLock);
    KeInitializeSpinLock(&g_Filter.QueueLock);

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.EvtCleanupCallback = ZiyeAsterEvtDriverContextCleanup;

    WDF_DRIVER_CONFIG_INIT(&config, ZiyeAsterEvtDeviceAdd);
    status = WdfDriverCreate(DriverObject,
                             RegistryPath,
                             &attributes,
                             &config,
                             &driver);
    if (!NT_SUCCESS(status)) {
        ZiyeAsterLogStatus("WdfDriverCreate FAILED", status);
        return status;
    }

    /* Best-effort only; filters must still load if this fails. */
    (void)ZiyeAsterCreateControlDevice(driver);

    ZiyeAsterLog("DriverEntry OK");
    return STATUS_SUCCESS;
}

VOID
ZiyeAsterEvtDriverContextCleanup(
    _In_ WDFOBJECT DriverObject
)
{
    UNREFERENCED_PARAMETER(DriverObject);
    PAGED_CODE();
}

VOID
ZiyeAsterSetControlDevice(
    _In_ WDFDEVICE Device
)
{
    g_Filter.ControlDevice = Device;
}

NTSTATUS
ZiyeAsterEvtDeviceAdd(
    _In_ WDFDRIVER Driver,
    _Inout_ PWDFDEVICE_INIT DeviceInit
)
{
    NTSTATUS status;
    WDFDEVICE device;
    WDF_OBJECT_ATTRIBUTES attributes;
    PDEVICE_CONTEXT deviceContext;
    WDF_IO_QUEUE_CONFIG queueConfig;

    UNREFERENCED_PARAMETER(Driver);
    PAGED_CODE();

    WdfFdoInitSetFilter(DeviceInit);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        ZiyeAsterLogStatus("WdfDeviceCreate FAILED", status);
        return status;
    }

    deviceContext = DeviceGetContext(device);
    RtlZeroMemory(deviceContext, sizeof(*deviceContext));
    deviceContext->IsControlDevice = FALSE;
    deviceContext->SeatId = ZIYEASTER_SEAT_UNASSIGNED;
    deviceContext->DeviceKind = 0;
    deviceContext->ConnectDataValid = FALSE;
    KeInitializeSpinLock(&deviceContext->InstanceLock);

    /* PnP property query only (no filesystem). Best-effort. */
    ZiyeAsterCaptureInstanceHash(device);

    /*
     * Queue required for isolation when policy Enabled.
     * Disabled policy => handlers SEND_AND_FORGET (passthrough).
     * If queue create fails: still SUCCESS so KMDF auto-forwards (no brick).
     */
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoDefault = ZiyeAsterEvtIoDefault;
    queueConfig.EvtIoRead = ZiyeAsterEvtIoRead;
    queueConfig.EvtIoDeviceControl = ZiyeAsterEvtIoDeviceControl;
    queueConfig.EvtIoInternalDeviceControl = ZiyeAsterEvtIoInternalDeviceControl;

    status = WdfIoQueueCreate(device,
                              &queueConfig,
                              WDF_NO_OBJECT_ATTRIBUTES,
                              WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        ZiyeAsterLogStatus("WdfIoQueueCreate failed; auto-passthrough", status);
        return STATUS_SUCCESS;
    }

    ZiyeAsterLog3U(
        "EvtDeviceAdd OK kind/id/ok",
        (ULONG)deviceContext->DeviceKind,
        deviceContext->HasInstanceId ? (ULONG)deviceContext->InstanceIdChars : 0u,
        1u);
    return STATUS_SUCCESS;
}

NTSTATUS
ZiyeAsterCreateControlDevice(
    _In_ WDFDRIVER Driver
)
{
    PWDFDEVICE_INIT deviceInit;
    NTSTATUS status;
    WDFDEVICE controlDevice;
    WDF_OBJECT_ATTRIBUTES attributes;
    PDEVICE_CONTEXT ctx;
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

    RtlInitUnicodeString(&deviceName, ZIYEASTER_DEVICE_NAME_KERNEL);
    status = WdfDeviceInitAssignName(deviceInit, &deviceName);
    if (!NT_SUCCESS(status)) {
        WdfDeviceInitFree(deviceInit);
        return status;
    }

    WdfDeviceInitSetDeviceType(deviceInit, FILE_DEVICE_UNKNOWN);
    WdfDeviceInitSetExclusive(deviceInit, FALSE);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&deviceInit, &attributes, &controlDevice);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = DeviceGetContext(controlDevice);
    RtlZeroMemory(ctx, sizeof(*ctx));
    ctx->IsControlDevice = TRUE;

    RtlInitUnicodeString(&symlink, ZIYEASTER_SYMLINK_NAME);
    status = WdfDeviceCreateSymbolicLink(controlDevice, &symlink);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(controlDevice);
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = ZiyeAsterEvtIoDeviceControl;
    status = WdfIoQueueCreate(controlDevice,
                              &queueConfig,
                              WDF_NO_OBJECT_ATTRIBUTES,
                              WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        WdfObjectDelete(controlDevice);
        return status;
    }

    WdfControlFinishInitializing(controlDevice);
    ZiyeAsterSetControlDevice(controlDevice);
    return STATUS_SUCCESS;
}
