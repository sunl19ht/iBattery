from http.cookiejar import Cookie
from pathlib import Path
from tempfile import TemporaryDirectory
import sys
from unittest.mock import Mock, PropertyMock, patch

from pyicloud import PyiCloudService
from pyicloud.services.account import AccountStorage

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "worker"))
import cloud


def sample(**fields):
    device = Mock()
    device.status.return_value = fields
    return device


with TemporaryDirectory() as temp:
    cache = Path(temp)
    worker = cloud.Worker(cache)
    assert worker.run({"command": "probe"})["status"] == "ok"
    assert worker.run({"command": "restore"}) == {"status": "signed_out"}

    rows = list(cloud.battery_rows({
        "raw-phone-id": sample(deviceClass="iPhone", name="手机", batteryLevel=0.742, batteryStatus="Charging"),
        "raw-watch-id": sample(rawDeviceModel="Watch7,2", batteryLevel=0),
        "raw-mac-id": sample(deviceDisplayName="MacBook Air", batteryLevel=None),
        "raw-ipad-id": sample(deviceClass="iPad", batteryLevel=-1),
        "raw-pods-id": sample(deviceClass="AudioAccessory", deviceModel="AirPodsPro2", batteryLevel=0.3),
    }))
    assert [(row["kind"], row["percent"], row["charging"]) for row in rows] == [
        ("phone", 74, True), ("watch", 0, None), ("mac", None, None), ("tablet", None, None), ("airpods", 30, None),
    ]
    assert rows[0]["name"] == "手机" and len(rows[0]["id"]) == 64
    def mac_percent(level, status):
        device = sample(deviceClass="MacBookPro", batteryLevel=level, batteryStatus=status)
        return next(cloud.battery_rows({"mac": device}))["percent"]

    assert mac_percent(0.0, "Unknown") is None
    assert mac_percent(0, None) is None
    assert mac_percent(0, "NotCharging") == 0
    assert mac_percent(0.64, "Unknown") == 64

    service = PyiCloudService("fixture@example.test", cookie_directory=str(cache), authenticate=False)
    assert isinstance(service.session, cloud.PrivateSession)
    service.session.data.update(session_token="fake-token", akdata="exclude")
    service.session.cookies.set_cookie(Cookie(0, "test", "example", None, False, "example.test", True, False,
                                              "/", True, True, None, True, None, None, {}, False))
    state = service.session.export_state()
    assert "akdata" not in state["session"]
    restart = PyiCloudService("fixture@example.test", cookie_directory=str(cache), authenticate=False)
    restart.session.import_state(state)
    assert restart.session.data["session_token"] == "fake-token"
    assert restart.session.cookies["test"] == "example"
    service.session._save_session_data()
    assert not any(cache.iterdir())

    fake = Mock(spec=PyiCloudService)
    fake.session = service.session
    fake.requires_2fa = True
    fake.requires_2sa = False
    fake.request_2fa_code.return_value = True
    fake.two_factor_delivery_method = "sms"
    fake.validate_2fa_code.side_effect = [False, True]
    fake.is_trusted_session = True
    phone = sample(deviceClass="iPhone", deviceDisplayName="iPhone 16", deviceStatus="200", batteryLevel=0.75)
    phone.sound_available = True
    phone.location = {"latitude": 30.0, "longitude": 120.0, "timeStamp": 1700000000000, "isOld": True}
    fake.devices.devices = {"test": phone}
    fake.account.refresh_storage.return_value = AccountStorage({
        "storageUsageInfo": {"usedStorageInBytes": 200, "totalStorageInBytes": 400},
        "storageUsageByMedia": [{"mediaKey": "photos", "usageInBytes": 120}],
    })
    with patch.object(cloud, "PyiCloudService", return_value=fake) as factory, patch.object(
        cloud, "dpapi", side_effect=lambda data, encrypt: data[::-1]
    ):
        assert cloud.handle(worker, {"command": "login", "email": "fixture@example.test", "password": "do-not-save",
                                     "china_mainland": True}) == {"status": "mfa", "method": "sms"}
        assert factory.call_args.kwargs["locate"] is False and factory.call_args.kwargs["china_mainland"] is True
        assert cloud.handle(worker, {"command": "verify", "code": "000000"}) == {"status": "bad_code"}
        with patch.object(type(fake), "devices", new_callable=PropertyMock, create=True) as find_my:
            find_my.side_effect = cloud.errors.PyiCloudServiceUnavailable("Find My unavailable")
            assert cloud.handle(worker, {"command": "verify", "code": "123456"}) == {"status": "authenticated"}
            find_my.assert_not_called()
            assert cloud.handle(worker, {"command": "poll"}) == {"status": "find_my_unavailable"}
        row = cloud.handle(worker, {"command": "poll"})["devices"][0]
        assert (row["percent"], row["model"], row["availability"], row["can_play_sound"]) == (75, "iPhone 16", "online", True)
        fake.devices.refresh.assert_not_called()
        assert cloud.handle(worker, {"command": "locate", "device_id": row["id"]}) == {
            "status": "ok", "location": {"latitude": 30.0, "longitude": 120.0,
                                         "timestamp_ms": 1700000000000, "is_old": True}}
        fake.devices.refresh.assert_called_once_with(locate=True)
        assert cloud.handle(worker, {"command": "sound", "device_id": "a" * 64}) == {"status": "device_unavailable"}
        phone.play_sound.assert_not_called()
        assert cloud.handle(worker, {"command": "sound", "device_id": row["id"]}) == {"status": "ok"}
        phone.play_sound.assert_called_once_with()
        assert cloud.handle(worker, {"command": "storage"}) == {
            "status": "ok", "storage": {"used_bytes": 200, "total_bytes": 400, "categories": {"photos": 120}}}
        with patch.object(worker, "poll", side_effect=cloud.errors.PyiCloudAPIResponseException("Limited", code=429)):
            assert cloud.handle(worker, {"command": "poll"}) == {"status": "rate_limited"}
        assert b"do-not-save" not in worker.session_file.read_bytes()[::-1]
        assert fake._password_raw is None
        fake.requires_2fa = False
        assert cloud.handle(worker, {"command": "restore"}) == {"status": "authenticated"}
        assert cloud.handle(worker, {"command": "poll"})["devices"][0]["percent"] == 75
        assert factory.call_args.kwargs["password"] is None
        assert cloud.handle(worker, {"command": "logout"})["status"] == "signed_out"
        assert not worker.session_file.exists()
    if sys.platform == "win32":
        secret = b"DPAPI round trip"
        encrypted = cloud.dpapi(secret, True)
        assert encrypted != secret and cloud.dpapi(encrypted, False) == secret

print("iCloud worker smoke passed (fixtures, no Apple requests)")
