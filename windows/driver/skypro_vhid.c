/*
 * skypro_vhid.c — Reference KMDF + Microsoft Virtual HID Framework (vhf.sys) driver
 *
 * Mirrors Skypro's macOS roadmap ("Independent Skypro DriverKit .dext"):
 * once signed with an EV/WHQL Hardware Compatibility certificate, this KMDF driver
 * exposes \\.\SkyproVhid and submits native HID keyboard & pointing reports directly
 * through Microsoft's built-in vhf.sys without hooking or process injection.
 */

#include <ntddk.h>
#include <wdf.h>
#include <vhf.h>
#include "skypro_vhid_ioctl.h"

#define SKYPRO_REPORT_ID_KBD   1
#define SKYPRO_REPORT_ID_MOUSE 2

#pragma pack(push, 1)
typedef struct _SKYPRO_KBD_HID_PACKET {
    UCHAR ReportId;
    UCHAR Modifiers;
    UCHAR Reserved;
    UCHAR Keys[6];
} SKYPRO_KBD_HID_PACKET;

typedef struct _SKYPRO_MOUSE_HID_PACKET {
    UCHAR ReportId;
    UCHAR Buttons;
    CHAR  X;
    CHAR  Y;
    CHAR  Wheel;
    CHAR  HWheel;
} SKYPRO_MOUSE_HID_PACKET;
#pragma pack(pop)

static const UCHAR g_SkyproHidReportDescriptor[] = {
    /* Keyboard (Report ID 1) */
    0x05, 0x01,       /* USAGE_PAGE (Generic Desktop) */
    0x09, 0x06,       /* USAGE (Keyboard) */
    0xA1, 0x01,       /* COLLECTION (Application) */
    0x85, SKYPRO_REPORT_ID_KBD,
    0x05, 0x07,       /*   USAGE_PAGE (Keyboard/Keypad) */
    0x19, 0xE0,       /*   USAGE_MINIMUM (LeftControl) */
    0x29, 0xE7,       /*   USAGE_MAXIMUM (RightGUI) */
    0x15, 0x00,       /*   LOGICAL_MINIMUM (0) */
    0x25, 0x01,       /*   LOGICAL_MAXIMUM (1) */
    0x75, 0x01,       /*   REPORT_SIZE (1) */
    0x95, 0x08,       /*   REPORT_COUNT (8) */
    0x81, 0x02,       /*   INPUT (Data,Var,Abs) */
    0x95, 0x01,       /*   REPORT_COUNT (1) */
    0x75, 0x08,       /*   REPORT_SIZE (8) */
    0x81, 0x03,       /*   INPUT (Const,Var,Abs) */
    0x95, 0x06,       /*   REPORT_COUNT (6) */
    0x75, 0x08,       /*   REPORT_SIZE (8) */
    0x15, 0x00,       /*   LOGICAL_MINIMUM (0) */
    0x25, 0xFF,       /*   LOGICAL_MAXIMUM (255) */
    0x19, 0x00,       /*   USAGE_MINIMUM (0) */
    0x29, 0xFF,       /*   USAGE_MAXIMUM (255) */
    0x81, 0x00,       /*   INPUT (Data,Array,Abs) */
    0xC0,             /* END_COLLECTION */

    /* Mouse (Report ID 2) */
    0x05, 0x01,       /* USAGE_PAGE (Generic Desktop) */
    0x09, 0x02,       /* USAGE (Mouse) */
    0xA1, 0x01,       /* COLLECTION (Application) */
    0x85, SKYPRO_REPORT_ID_MOUSE,
    0x09, 0x01,       /*   USAGE (Pointer) */
    0xA1, 0x00,       /*   COLLECTION (Physical) */
    0x05, 0x09,       /*     USAGE_PAGE (Button) */
    0x19, 0x01,       /*     USAGE_MINIMUM (Button 1) */
    0x29, 0x03,       /*     USAGE_MAXIMUM (Button 3) */
    0x15, 0x00,       /*     LOGICAL_MINIMUM (0) */
    0x25, 0x01,       /*     LOGICAL_MAXIMUM (1) */
    0x95, 0x03,       /*     REPORT_COUNT (3) */
    0x75, 0x01,       /*     REPORT_SIZE (1) */
    0x81, 0x02,       /*     INPUT (Data,Var,Abs) */
    0x95, 0x01,       /*     REPORT_COUNT (1) */
    0x75, 0x05,       /*     REPORT_SIZE (5) */
    0x81, 0x03,       /*     INPUT (Const,Var,Abs) */
    0x05, 0x01,       /*     USAGE_PAGE (Generic Desktop) */
    0x09, 0x30,       /*     USAGE (X) */
    0x09, 0x31,       /*     USAGE (Y) */
    0x09, 0x38,       /*     USAGE (Wheel) */
    0x15, 0x81,       /*     LOGICAL_MINIMUM (-127) */
    0x25, 0x7F,       /*     LOGICAL_MAXIMUM (127) */
    0x75, 0x08,       /*     REPORT_SIZE (8) */
    0x95, 0x03,       /*     REPORT_COUNT (3) */
    0x81, 0x06,       /*     INPUT (Data,Var,Rel) */
    0x05, 0x0C,       /*     USAGE_PAGE (Consumer) */
    0x0A, 0x38, 0x02, /*     USAGE (AC Pan) */
    0x95, 0x01,       /*     REPORT_COUNT (1) */
    0x81, 0x06,       /*     INPUT (Data,Var,Rel) */
    0xC0,             /*   END_COLLECTION */
    0xC0              /* END_COLLECTION */
};

typedef struct _DEVICE_CONTEXT {
    VHFHANDLE VhfHandle;
    BOOLEAN   Started;
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, GetDeviceContext)

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD SkyproEvtDeviceAdd;
EVT_WDF_OBJECT_CONTEXT_CLEANUP SkyproEvtDeviceCleanup;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL SkyproEvtIoDeviceControl;

static NTSTATUS SubmitPacket(PDEVICE_CONTEXT ctx, UCHAR reportId, PVOID packet, ULONG len)
{
    HID_XFER_PACKET xfer;
    if (!ctx->Started || ctx->VhfHandle == NULL) {
        return STATUS_DEVICE_NOT_READY;
    }
    RtlZeroMemory(&xfer, sizeof(xfer));
    xfer.reportId = reportId;
    xfer.reportBuffer = (PUCHAR)packet;
    xfer.reportBufferLen = len;
    return VhfReadReportSubmit(ctx->VhfHandle, &xfer);
}

static VOID SkyproResetVirtualDevices(PDEVICE_CONTEXT ctx)
{
    SKYPRO_KBD_HID_PACKET kbd;
    SKYPRO_MOUSE_HID_PACKET mouse;
    RtlZeroMemory(&kbd, sizeof(kbd));
    kbd.ReportId = SKYPRO_REPORT_ID_KBD;
    (VOID)SubmitPacket(ctx, SKYPRO_REPORT_ID_KBD, &kbd, sizeof(kbd));

    RtlZeroMemory(&mouse, sizeof(mouse));
    mouse.ReportId = SKYPRO_REPORT_ID_MOUSE;
    (VOID)SubmitPacket(ctx, SKYPRO_REPORT_ID_MOUSE, &mouse, sizeof(mouse));
}

VOID SkyproEvtIoDeviceControl(
    WDFQUEUE Queue,
    WDFREQUEST Request,
    size_t OutputBufferLength,
    size_t InputBufferLength,
    ULONG IoControlCode)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PDEVICE_CONTEXT ctx = GetDeviceContext(device);
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    size_t bytesReturned = 0;

    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    switch (IoControlCode) {
    case IOCTL_SKYPRO_VHID_STATUS: {
        SKYPRO_VHID_STATUS *out = NULL;
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(*out), (PVOID *)&out, NULL);
        if (NT_SUCCESS(status)) {
            RtlZeroMemory(out, sizeof(*out));
            out->driver_activated = 1;
            out->driver_connected = ctx->Started ? 1 : 0;
            out->kbd_ready = ctx->Started ? 1 : 0;
            out->pointing_ready = ctx->Started ? 1 : 0;
            bytesReturned = sizeof(*out);
        }
        break;
    }

    case IOCTL_SKYPRO_VHID_SUBMIT_POINTING: {
        SKYPRO_VHID_POINTING_INPUT *in = NULL;
        status = WdfRequestRetrieveInputBuffer(Request, sizeof(*in), (PVOID *)&in, NULL);
        if (NT_SUCCESS(status)) {
            SKYPRO_MOUSE_HID_PACKET pkt;
            RtlZeroMemory(&pkt, sizeof(pkt));
            pkt.ReportId = SKYPRO_REPORT_ID_MOUSE;
            pkt.Buttons = (UCHAR)(in->buttons & 0x07u);
            pkt.X = (CHAR)in->x;
            pkt.Y = (CHAR)in->y;
            pkt.Wheel = (CHAR)in->vertical_wheel;
            pkt.HWheel = (CHAR)in->horizontal_wheel;
            status = SubmitPacket(ctx, SKYPRO_REPORT_ID_MOUSE, &pkt, sizeof(pkt));
        }
        break;
    }

    case IOCTL_SKYPRO_VHID_SUBMIT_KEYBOARD: {
        SKYPRO_VHID_KEYBOARD_REPORT *in = NULL;
        status = WdfRequestRetrieveInputBuffer(Request, sizeof(*in), (PVOID *)&in, NULL);
        if (NT_SUCCESS(status)) {
            SKYPRO_KBD_HID_PACKET pkt;
            ULONG outIdx = 0;
            ULONG i;
            RtlZeroMemory(&pkt, sizeof(pkt));
            pkt.ReportId = SKYPRO_REPORT_ID_KBD;
            pkt.Modifiers = in->modifiers;
            for (i = 0; i < 32 && outIdx < 6; i++) {
                if (in->keys[i] != 0 && in->keys[i] <= 0xFF) {
                    pkt.Keys[outIdx++] = (UCHAR)in->keys[i];
                }
            }
            status = SubmitPacket(ctx, SKYPRO_REPORT_ID_KBD, &pkt, sizeof(pkt));
        }
        break;
    }

    case IOCTL_SKYPRO_VHID_RESET:
        SkyproResetVirtualDevices(ctx);
        status = STATUS_SUCCESS;
        break;

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, bytesReturned);
}

VOID SkyproEvtDeviceCleanup(WDFOBJECT DeviceObject)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext((WDFDEVICE)DeviceObject);
    if (ctx->VhfHandle != NULL) {
        SkyproResetVirtualDevices(ctx);
        VhfDelete(ctx->VhfHandle, TRUE);
        ctx->VhfHandle = NULL;
        ctx->Started = FALSE;
    }
}

NTSTATUS SkyproEvtDeviceAdd(WDFDRIVER Driver, PWDFDEVICE_INIT DeviceInit)
{
    NTSTATUS status;
    WDF_OBJECT_ATTRIBUTES attrs;
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    VHF_CONFIG vhfConfig;
    WDF_IO_QUEUE_CONFIG queueConfig;
    DECLARE_CONST_UNICODE_STRING(symLink, SKYPRO_VHID_DOS_DEVICE_NAME);

    UNREFERENCED_PARAMETER(Driver);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attrs, DEVICE_CONTEXT);
    attrs.EvtCleanupCallback = SkyproEvtDeviceCleanup;

    status = WdfDeviceCreate(&DeviceInit, &attrs, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = WdfDeviceCreateSymbolicLink(device, &symLink);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = GetDeviceContext(device);
    RtlZeroMemory(ctx, sizeof(*ctx));

    VHF_CONFIG_INIT(&vhfConfig,
                    WdfDeviceWdmGetDeviceObject(device),
                    sizeof(g_SkyproHidReportDescriptor),
                    (PUCHAR)g_SkyproHidReportDescriptor);
    vhfConfig.VendorID = 0x16C0;
    vhfConfig.ProductID = 0x27DB;
    vhfConfig.VersionNumber = 0x0100;

    status = VhfCreate(&vhfConfig, &ctx->VhfHandle);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = VhfStart(ctx->VhfHandle);
    if (!NT_SUCCESS(status)) {
        VhfDelete(ctx->VhfHandle, TRUE);
        ctx->VhfHandle = NULL;
        return status;
    }
    ctx->Started = TRUE;

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = SkyproEvtIoDeviceControl;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    return status;
}

NTSTATUS DriverEntry(PDRIVER_OBJECT DriverObject, PUNICODE_STRING RegistryPath)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, SkyproEvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}
