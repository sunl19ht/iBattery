# iBattery

iBattery 是一款 Windows 11 桌面电量卡片。它在 Windows 上集中显示 iPhone、iPad、Mac、Apple Watch 和 AirPods 的电量、设备名称与型号。

## 功能

| 功能 | 使用方式 |
| --- | --- |
| Apple 设备电量 | 连接 iCloud 后，读取「查找」返回的设备、电量和充电状态。默认每 30 秒刷新一次，也可手动刷新。 |
| AirPods 电量 | 通过 Windows 蓝牙接收附近 AirPods 的广播，显示左耳、右耳和充电盒的估算电量。 |
| 设备详情 | 点击设备行展开详情，查看读数时间、近 24 小时电量趋势，以及支持的位置查询和响铃操作。 |
| iCloud 储存空间 | 在「iCloud 设置」中查看已用容量、总容量和 Apple 提供的分类。 |
| 桌面与任务栏 | 拖动标题移动卡片，点「−」最小化，再从任务栏恢复。界面跟随 Windows 外观和无障碍设置。 |

## 开始使用

1. 按下方步骤生成 `dist\BatteryCard-Windows-x64.zip`。
2. 完整解压，运行其中的 `BatteryCard\BatteryCard.exe`。运行包自带 .NET 和 Python。
3. 点「连接 iCloud」，按提示完成 Apple 账户验证。仅当 Apple 账户地区为中国大陆时勾选对应选项。
4. 如需读取 AirPods 的蓝牙电量，打开 Windows 蓝牙，将 AirPods 放在盒中、靠近电脑并打开盒盖。

想先预览界面，可以在解压后的 `BatteryCard` 目录运行演示模式。演示模式使用模拟数据，关闭 iCloud 连接和蓝牙扫描。

```powershell
.\BatteryCard.exe --demo
```

## 从源码构建

在 Windows x64 上安装 **.NET 10 SDK**、**Python 3.10 或更新版本**和 **uv**。安装后重新打开 PowerShell，让新会话读取更新后的 PATH。

```powershell
git clone https://github.com/sunl19ht/iBattery.git
cd iBattery
dotnet --list-sdks
python --version
uv --version
python .\build.py
```

构建过程需要联网。脚本发布自包含的 Windows x64 程序，按 [requirements-win.txt](requirements-win.txt) 安装锁定的 Python 依赖，并校验嵌入式 Python 压缩包的 SHA-256。使用 `--output` 可指定运行包路径。

如果 `dotnet publish` 提示找不到 SDK，请检查 `dotnet --list-sdks` 是否列出了 10.0 SDK。若 PowerShell 能看到刚安装的程序，但构建仍找不到 `uv`，可用 `--uv` 传入 `uv.exe` 的完整路径。

## 数据与隐私

- iCloud 数据来自 [PyiCloud](https://pyicloud.readthedocs.io/en/latest/) 使用的 Apple 网页接口。Apple 可能返回缓存读数或暂时缺少电量。界面标注的是本机读取时间，电量趋势从本机开始记录。Apple 限流时，自动刷新会暂停 10 分钟。
- AirPods 的蓝牙读数通常以约 10% 为步长。附近有多组 AirPods 时，界面优先显示一组广播。缩略图是设备类别示意，型号以 Apple 返回的数据或蓝牙报文为准。
- 点「查看位置」会请求 Apple 刷新账户内设备的位置，卡片显示所选设备的结果。点「在 Apple 地图中打开」会将显示的位置传给 Apple 地图。支持响铃的 AirPods 充电盒可通过 Apple 设备上的「查找」操作。
- Apple 账户密码保留在登录进程内，会话由 Windows DPAPI 按当前 Windows 用户加密。会话、读取记录和窗口位置存放在 `%LOCALAPPDATA%\BatteryCard`。在应用内退出 iCloud 会清除本机保存的会话和 iCloud 电量记录。

## 测试

AirPods 报文解析与 iCloud 工作进程均有冒烟测试。iCloud 测试使用模拟会话和设备数据。

```powershell
dotnet run --project .\tests\ParserSmoke.csproj
uv run --python 3.14 --with-requirements requirements-win.txt python .\tests\cloud_smoke.py
```

## 项目结构

- 根目录为 C# / WPF 桌面应用，包括设备列表、动画和蓝牙读取。
- [worker/cloud.py](worker/cloud.py) 负责 iCloud 会话与数据请求。
- [Assets](Assets/) 存放设备缩略图，[tests](tests/) 存放冒烟测试。
- [build.py](build.py) 生成 Windows 运行包。

第三方组件和引用代码的署名见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
