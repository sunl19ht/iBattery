"""BatteryCard's iCloud worker. All messages and credentials use private pipes."""

import ctypes
from ctypes import wintypes
from hashlib import sha256
from http.cookiejar import Cookie
import json
import logging
import math
from pathlib import Path
import sys

from pyicloud import PyiCloudService, base, exceptions as errors
from pyicloud.session import NON_PERSISTED_SESSION_KEYS, PyiCloudSession
from requests import exceptions as requests_errors


logging.disable(logging.CRITICAL)


class Blob(ctypes.Structure):
    _fields_ = [("length", wintypes.DWORD), ("data", ctypes.c_void_p)]


def dpapi(data, encrypt):
    crypt32 = ctypes.WinDLL("crypt32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    operation = crypt32.CryptProtectData if encrypt else crypt32.CryptUnprotectData
    operation.argtypes = [ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p,
                          ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(Blob)]
    operation.restype = wintypes.BOOL
    kernel32.LocalFree.argtypes = [ctypes.c_void_p]
    kernel32.LocalFree.restype = ctypes.c_void_p
    buffer = ctypes.create_string_buffer(data)
    source = Blob(len(data), ctypes.addressof(buffer))
    target = Blob()
    if not operation(ctypes.byref(source), None, None, None, None, 1, ctypes.byref(target)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        return ctypes.string_at(target.data, target.length)
    finally:
        kernel32.LocalFree(target.data)


class PrivateSession(PyiCloudSession):
    """Keep pyicloud's default plaintext persistence disabled for this process."""

    def _load_session_data(self):
        pass

    def _save_session_data(self, *, raise_errors=False):
        pass

    def import_state(self, state):
        self.data.update(state["session"])
        for record in state["cookies"]:
            raw = dict(record)
            raw["rest"] = raw.pop("_rest")
            cookie = Cookie(**raw)
            if not cookie.is_expired():
                self.cookies.set_cookie(cookie)

    def export_state(self):
        return {
            "session": {k: v for k, v in self.data.items() if k not in NON_PERSISTED_SESSION_KEYS},
            "cookies": [vars(cookie) for cookie in self.cookies if not cookie.is_expired()],
        }


def device_kind(value):
    model = value.lower()
    for names, kind in [(('iphone',), 'phone'), (('ipad',), 'tablet'),
                        (('mac',), 'mac'), (('watch', 'applewatch'), 'watch'),
                        (('airpods',), 'airpods')]:
        if model.startswith(names):
            return kind
    return None


def battery_rows(devices):
    for remote_id, device in devices.items():
        state = device.status(["batteryStatus", "deviceClass", "rawDeviceModel", "modelDisplayName", "deviceModel"])
        clues = [state.get(k) for k in ("deviceClass", "rawDeviceModel", "modelDisplayName", "deviceDisplayName", "deviceModel")]
        kind = next((kind for clue in clues if isinstance(clue, str)
                     if (kind := device_kind(clue))), None)
        if not kind:
            continue
        level = state.get("batteryLevel")
        percent = None
        if type(level) in (int, float) and level >= 0 and level <= 1 and math.isfinite(level):
            percent = round(level * 100)
        raw_status = state.get("batteryStatus")
        charging = {"Charging": True, "Charged": False, "NotCharging": False}.get(str(raw_status))
        if kind in ("mac", "airpods") and percent == 0 and charging is None:
            # Find My may use 0.0 with Unknown when it has no battery reading.
            percent = None
        model = next((value for key in ("deviceDisplayName", "modelDisplayName", "rawDeviceModel")
                      if isinstance(value := state.get(key), str) and value.strip()), None)
        # Unknown and pending web status codes are not reliable online/offline readings.
        availability = {"200": "online", "201": "offline"}.get(str(state.get("deviceStatus")))
        yield {"id": sha256(remote_id.encode()).hexdigest(),
               "name": str(state.get("name") or state.get("deviceDisplayName") or kind)[:160],
               "kind": kind, "percent": percent, "charging": charging,
               "model": model[:160] if model else None, "availability": availability,
               "can_play_sound": device.sound_available is True}


def location_reply(device):
    point = device.location
    if not isinstance(point, dict):
        return {"status": "location_unavailable"}
    lat, lon = point.get("latitude"), point.get("longitude")
    if not (type(lat) in (float, int) and -90 <= lat <= 90
            and type(lon) in (float, int) and -180 <= lon <= 180):
        return {"status": "location_unavailable"}
    timestamp = point.get("timeStamp")
    return {"status": "ok", "location": {
        "latitude": lat, "longitude": lon, "is_old": point.get("isOld") is True,
        "timestamp_ms": timestamp if type(timestamp) is int and 0 < timestamp <= 253402300799999 else None,
    }}


class Worker:
    def __init__(self, directory):
        self.directory = directory
        self.session_file = directory / "icloud.dat"
        self.api = None
        self.pending = False
        self.manager_open = False
        self.account = None
        base.PyiCloudSession = PrivateSession

    def run(self, request):
        command = request["command"]
        if command == "probe":
            return {"status": "ok", "version": sys.version.split()[0]}
        if command == "logout":
            self.session_file.unlink(missing_ok=True)
            self.close()
            return {"status": "signed_out"}
        if command in ("restore", "login"):
            return self.connect(request)
        if self.api is None:
            return {"status": "needs_login" if self.session_file.exists() else "signed_out"}
        if command == "poll":
            if self.pending:
                return {"status": "mfa"}
            return self.poll()
        if self.pending and command == "request_code":
            return self.request_code()
        if self.pending and command == "verify":
            try:
                valid = self.api.validate_2fa_code(request["code"])
            except errors.PyiCloudTrustedDeviceChallengeRequiredException:
                return {"status": "new_code"}
            if not valid:
                return {"status": "bad_code"}
            return self.finish_login()
        if not self.pending and command == "storage":
            return self.storage()
        if not self.pending and command in ("locate", "sound"):
            return self.device_action(command, request.get("device_id"))
        return {"status": "needs_login"}

    def connect(self, request):
        self.close()
        restore = request["command"] == "restore"
        if restore and not self.session_file.exists():
            return {"status": "signed_out"}
        try:
            saved = json.loads(dpapi(self.session_file.read_bytes(), False)) if self.session_file.exists() else None
        except (OSError, ValueError):
            saved = None
        if restore and not saved:
            return {"status": "needs_login"}
        self.account = {
            "email": (saved if restore else request)["email"],
            "china_mainland": (saved if restore else request)["china_mainland"],
        }
        reuse = saved and all(saved.get(k) == v for k, v in self.account.items())
        self.api = PyiCloudService(
            self.account["email"], password=None if restore else request["password"],
            cookie_directory=str(self.directory), client_id=saved["session"].get("client_id") if reuse else None,
            authenticate=False, refresh_interval=None, locate=False, with_family=False,
            china_mainland=self.account["china_mainland"],
        )
        if reuse:
            self.api.session.import_state(saved)
        self.api.authenticate()
        if self.api.requires_2fa or self.api.requires_2sa:
            if restore:
                self.close()
                return {"status": "needs_login"}
            self.pending = True
            return self.request_code()
        return self.finish_login()

    def request_code(self):
        sent = self.api.request_2fa_code()
        method = self.api.two_factor_delivery_method
        if method == "security_key":
            return {"status": "security_key"}
        return {"status": "mfa" if sent else "code_unavailable", "method": method}

    def finish_login(self):
        self.pending = False
        self.api._password_raw = None  # Retain the trusted session, never persist the password.
        self.save()
        return {"status": "authenticated"}

    def save(self):
        if not self.api.is_trusted_session:
            return
        state = self.account | self.api.session.export_state()
        encrypted = dpapi(json.dumps(state).encode(), True)
        self.directory.mkdir(parents=True, exist_ok=True)
        temporary = self.session_file.with_suffix(".tmp")
        try:
            temporary.write_bytes(encrypted)
            temporary.replace(self.session_file)
        finally:
            temporary.unlink(missing_ok=True)

    def refresh_devices(self, locate):
        manager = self.api.devices
        if self.manager_open or locate:
            # pyicloud accumulates device objects across refreshes. Only show levels
            # from devices actually included in the current Find My response.
            manager._devices.clear()
            manager.refresh(locate=locate)
        self.manager_open = True
        return manager.devices

    def poll(self):
        rows = list(battery_rows(self.refresh_devices(locate=False)))
        self.save()
        return {"status": "ok", "devices": rows}

    def device_action(self, command, device_id):
        if not isinstance(device_id, str) or len(device_id) != 64:
            return {"status": "device_unavailable"}
        devices = self.refresh_devices(locate=command == "locate")
        for remote_id, device in devices.items():
            if sha256(remote_id.encode()).hexdigest() != device_id:
                continue
            if command == "locate":
                return location_reply(device)
            if device.sound_available is not True:
                return {"status": "sound_unavailable"}
            device.play_sound()
            return {"status": "ok"}
        return {"status": "device_unavailable"}

    def storage(self):
        storage = self.api.account.refresh_storage()
        usage = storage.usage
        if usage.total_storage_in_bytes <= 0:
            return {"status": "storage_unavailable"}
        categories = {}
        for name in ("photos", "backup", "docs", "mail", "messages"):
            item = storage.usages_by_media.get(name)
            if item is not None and type(item.usage_in_bytes) is int and item.usage_in_bytes >= 0:
                categories[name] = item.usage_in_bytes
        return {"status": "ok", "storage": {"used_bytes": usage.used_storage_in_bytes,
                    "total_bytes": usage.total_storage_in_bytes, "categories": categories}}

    def close(self):
        if self.api is not None:
            self.api.stop_monitoring()
            self.api._clear_trusted_device_bridge_state()
            self.api.session.close()
        self.api = None
        self.pending = False
        self.manager_open = False


def handle(worker, request):
    try:
        return worker.run(request)
    except errors.PyiCloudAccountLockedException:
        worker.close()
        return {"status": "locked"}
    except (errors.PyiCloudFailedLoginException, errors.PyiCloudAuthRequiredException):
        worker.close()
        return {"status": "login_failed" if request["command"] == "login" else "needs_login"}
    except (errors.PyiCloud2FARequiredException, errors.PyiCloud2SARequiredException):
        return {"status": "mfa" if worker.pending else "needs_login"}
    except (requests_errors.RequestException, errors.PyiCloudConnectionException):
        return {"status": "network"}
    except errors.PyiCloudAcceptTermsException:
        return {"status": "terms"}
    except (errors.PyiCloudServiceUnavailable, errors.PyiCloudNoDevicesException,
            errors.PyiCloudServiceNotActivatedException):
        return {"status": "storage_unavailable" if request["command"] == "storage" else "find_my_unavailable"}
    except errors.PyiCloudAPIResponseException as error:
        if getattr(error.response, "status_code", None) == 429 or str(error.code) == "429":
            return {"status": "rate_limited"}
        return {"status": "apple_error"}
    except OSError:
        return {"status": "storage_error"}
    except Exception:
        return {"status": "error"}


if __name__ == "__main__":
    worker = Worker(Path(sys.argv[1]))
    for line in sys.stdin:
        try:
            request = json.loads(line)
            reply = handle(worker, request)
        except (TypeError, ValueError, KeyError):
            reply = {"status": "error"}
        print(json.dumps(reply, ensure_ascii=True), flush=True)
