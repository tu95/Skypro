// sd_input_filter.h — Sender path filter for macOS Input Methods
//
// Lets synthetic events from macOS Input Methods (e.g., WeType, Squirrel, SCIM)
// pass through untouched so IME modifier/replacement events do not get relayed
// into the virtual keyboard and trigger stuck-modifier resets.

#ifndef SD_INPUT_FILTER_H
#define SD_INPUT_FILTER_H

#include <string.h>

// Matches executables inside standard macOS Input Methods directories:
//   /Library/Input Methods/...
//   /System/Library/Input Methods/...
//   /Users/<name>/Library/Input Methods/...
static inline int sdIsInputMethodPath(const char *path) {
    if (!path || path[0] == '\0') return 0;
    if (strncmp(path, "/Library/Input Methods/", 23) == 0) return 1;
    if (strncmp(path, "/System/Library/Input Methods/", 30) == 0) return 1;
    if (strncmp(path, "/Users/", 7) == 0) {
        const char *slash = strchr(path + 7, '/');
        if (slash && strncmp(slash, "/Library/Input Methods/", 23) == 0) return 1;
    }
    return 0;
}

#endif // SD_INPUT_FILTER_H
