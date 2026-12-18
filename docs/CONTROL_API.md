# Skypro Local Control API (UUID-Randomized Socket)

To reduce static, fingerprintable socket paths in `/tmp`, **Skypro generates a random UUID control socket path on first launch** inside the current user's private macOS temporary directory (`$TMPDIR/<uuid>.sock`, mode `0600`; it falls back to `/tmp/.<uuid>.sock` when `$TMPDIR` is too long for `sockaddr_un.sun_path`). The UUID is generated once on first launch and persisted in user defaults (`com.skypro.app` key `SDControlSocketUUID`), so the path is stable across restarts, and the socket file is cleaned up on exit.

The socket is created with mode `0600` and the server verifies each accepted peer with `getpeereid`: only the same UID as the Skypro process, or UID `0` (root), is accepted; other peers are logged and closed without processing a request. **This does not isolate other processes running as the same user** — any process under the same UID (and root) can connect and issue commands. Modes, paths, and peer checks are not an authorization boundary between same-user processes.

The root bridge socket (used internally between Skypro and `SkyproHIDBridge`) is a separate install-time randomized `/tmp/.<uuidv4>.sock` with mode `0600`, owned by the allowed console/login UID, and the bridge rejects peers whose UID does not match the allowed UID (`--allow-uid`, or the resolved default: euid for non-root, `/dev/console` owner for root) via `getpeereid`.

---

## Discovering the Active Socket

Skypro records its live control socket path in user-scoped `NSUserDefaults` (`com.skypro.app`):

```bash
SOCK="$(defaults read com.skypro.app SDControlSocketPath)"
```

You can also override the path explicitly at launch via `SKYPRO_CONTROL_SOCK=/path/to/sock`.

All requests and responses are single-line JSON objects delimited by `\n`.

---

## Commands

| `cmd` | Parameters | Description |
|---|---|---|
| `status` | — | Return PID, active randomized socket path, `prerequisitesReady`, mirror status, active input mode (`off` \| `vhid`), tap state, VHID bridge/driver health, and event counters (including `vhidRelay`, `unicodePassthrough`, `passthroughNorm`, `exitAssertFix`). |
| `mode` | `mode`: `"off"` \| `"vhid"` (aliases `on`, `mode2`, `mode2a` are also accepted for `vhid`) | Enable or disable DriverKit virtual HID input protection (enabling `vhid` is refused if `prerequisitesReady != 1`). |
| `mirror` | `enabled`: boolean *(optional)* | Enable or disable behind-window mirroring (enabling is refused if `prerequisitesReady != 1`). If `enabled` is omitted, returns the current state without changing it. |
| `vhid_status` | — | Actively probe `SkyproHIDBridge` and return the updated `status` payload. |
| `inspect_windows` | — | List up to 30 visible standard/panel windows with `CGWindow` and `SkyLight` sharing states and protection status. |
| `screenshot` | `path` *(optional string, defaults to random file in `$TMPDIR`)*, `wid`: uint32 *(optional number)*, `rect`: `"x,y,w,h"` *(optional string)* | Capture full screen, a specific window ID, or a screen rectangle via `screencapture -x`. `path` must stay under `/tmp/` or the user temp directory and must not contain `..`. |
| `synth_click` | `x`: number, `y`: number | Post a synthetic `CGEventPost(kCGHIDEventTap)` left click at `(x, y)` for built-in test panel before/after comparison. |

---

## Input Validation & Error Responses

Malformed requests return `{"ok":false,"error":"..."}` instead of crashing the server:

- Invalid JSON or a non-object JSON value → `invalid json`.
- Missing or non-string `cmd` → `missing cmd`; unknown `cmd` → `unknown cmd: ...`.
- `mirror` with a non-boolean JSON type for `enabled` (e.g. string/object/array; JSON numbers are also accepted through `NSNumber`, with nonzero treated as true) → `invalid enabled (expected boolean)`.
- `mode` with a non-string `mode` → `missing mode (off|vhid)`; unknown mode → `invalid mode (use off|vhid)`.
- `screenshot`: non-string `path` → `invalid path (expected string)`; non-string `rect` → `invalid rect (expected string)`; non-number `wid` → `invalid wid (expected number)`; malformed `rect` (not `x,y,w,h`) → `invalid rect format (expected x,y,w,h)`; path outside `/tmp/` or user temp dir, or containing `..` → `path must be under /tmp/ or user temp dir`.
- `synth_click`: missing/non-number `x` or `y` → `missing numeric x/y`; non-finite value → `non-finite x/y`.

---

## Examples

```bash
SOCK="$(defaults read com.skypro.app SDControlSocketPath)"

# Query status & virtual HID health
echo '{"cmd":"status"}' | nc -U "$SOCK"

# Toggle DriverKit virtual HID protection
echo '{"cmd":"mode","mode":"vhid"}' | nc -U "$SOCK"
echo '{"cmd":"mode","mode":"off"}'  | nc -U "$SOCK"

# Toggle behind-window mirroring
echo '{"cmd":"mirror","enabled":true}' | nc -U "$SOCK"

# Inspect on-screen windows & sharing states
echo '{"cmd":"inspect_windows"}' | nc -U "$SOCK"
```
