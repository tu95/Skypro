#ifndef SKYPRO_VHID_IOCTL_H
#define SKYPRO_VHID_IOCTL_H

#include <stdint.h>

#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <winioctl.h>
#endif

#define SKYPRO_VHID_DEVICE_NAME     L"\\Device\\SkyproVhid"
#define SKYPRO_VHID_DOS_DEVICE_NAME L"\\DosDevices\\SkyproVhid"
#define SKYPRO_VHID_USER_PATH       L"\\\\.\\SkyproVhid"

/* Must stay in exact lockstep with NativeVhfBackend.cs */
#define IOCTL_SKYPRO_VHID_STATUS          CTL_CODE(FILE_DEVICE_UNKNOWN, 0x800, METHOD_BUFFERED, FILE_ANY_ACCESS)
#define IOCTL_SKYPRO_VHID_SUBMIT_POINTING CTL_CODE(FILE_DEVICE_UNKNOWN, 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS)
#define IOCTL_SKYPRO_VHID_SUBMIT_KEYBOARD CTL_CODE(FILE_DEVICE_UNKNOWN, 0x802, METHOD_BUFFERED, FILE_ANY_ACCESS)
#define IOCTL_SKYPRO_VHID_RESET           CTL_CODE(FILE_DEVICE_UNKNOWN, 0x803, METHOD_BUFFERED, FILE_ANY_ACCESS)

#pragma pack(push, 1)

typedef struct _SKYPRO_VHID_STATUS {
    uint8_t driver_activated;
    uint8_t driver_connected;
    uint8_t kbd_ready;
    uint8_t pointing_ready;
    uint32_t reserved;
} SKYPRO_VHID_STATUS;

/* Report ID 1: Keyboard (exact match with VhidKeyboardInput: 67 bytes) */
typedef struct _SKYPRO_VHID_KEYBOARD_REPORT {
    uint8_t  report_id;
    uint8_t  modifiers;
    uint8_t  reserved;
    uint16_t keys[32];
} SKYPRO_VHID_KEYBOARD_REPORT;

/* Pointing input payload (exact match with VhidPointingInput: 8 bytes) */
typedef struct _SKYPRO_VHID_POINTING_INPUT {
    uint32_t buttons;
    int8_t   x;
    int8_t   y;
    int8_t   vertical_wheel;
    int8_t   horizontal_wheel;
} SKYPRO_VHID_POINTING_INPUT;

#pragma pack(pop)

#endif /* SKYPRO_VHID_IOCTL_H */
