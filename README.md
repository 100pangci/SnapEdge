<div align="center">
  <img src="src/SnapEdge.App/Assets/SnapEdge.svg" width="104" alt="SnapEdge 标志" />
  <h1>SnapEdge</h1>

<a name="project-top"></a>

<p align="center"><img src=".github/readme-banner.svg" width="100%" alt="Windows / Capture — One tap to capture"></p>

<p align="center"><a href="#guide-3">下载与安装</a> &nbsp; · &nbsp; <a href="#guide-4">使用说明</a> &nbsp; · &nbsp; <a href="#guide-2">截图目标与常见问题</a></p>
  <p>为 Windows 掌机、触摸屏设备与 GalGame / 视觉小说玩家设计的轻量级原生悬浮截图工具</p>
  <p><strong>轻触悬浮按钮，立即截取并保存当前游戏窗口。</strong></p>
  <p>
    <a href="https://github.com/100pangci/SnapEdge/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/100pangci/SnapEdge?label=release" /></a>
    <a href="https://github.com/100pangci/SnapEdge/blob/main/LICENSE"><img alt="License: MPL-2.0" src="https://img.shields.io/github/license/100pangci/SnapEdge?label=license" /></a>
    <a href="https://github.com/100pangci/SnapEdge/releases/latest"><img alt="Windows 10 2004+ x64" src="https://img.shields.io/badge/platform-Windows%2010%202004%2B%20%7C%20x64-0078D4" /></a>
    <a href="https://github.com/100pangci/SnapEdge/actions/workflows/ci.yml"><img alt="Build status" src="https://img.shields.io/github/actions/workflow/status/100pangci/SnapEdge/ci.yml?branch=main&label=build" /></a>
  </p>
</div>

SnapEdge 把截图按钮常驻在屏幕边缘。玩 GalGame 或视觉小说时，无需找键盘快捷键、框选区域或切换到其他工具，轻触按钮即可保存游戏画面。应用以原生 WPF 窗口运行，点击时不会主动抢走游戏焦点。

## v1.1.0 更新摘要

| 功能 | 怎么用 |
|---|---|
| 游戏独立配置 | 在「游戏配置」中添加游戏，切换窗口时自动应用。顶部始终分开显示正在编辑和实际生效的配置。 |
| 自动归档 | 在「截图与归档」中选根目录、归档方式和文件名模板，改动后立即预览完整路径。 |
| 窗口锁定 | 在「常规」或托盘菜单锁定当前窗口，也可从运行列表中指定一个窗口。 |
| 异步保存 | 编码和写盘在后台串行进行。第一张还在保存时可以继续取帧。 |
| 手柄截图 | 在「手柄」中开启 XInput，默认组合为 `Back + RB`，支持同一手柄的两键或三键组合。 |
| 按下取帧 | 按下即发起捕获，轻点松手才保存。拖动、触屏长按或取消时不写图、不复制。 |

<a name="guide-3"></a>

## 下载与安装

[前往 GitHub Releases 下载已发布版本](https://github.com/100pangci/SnapEdge/releases/latest)。本页说明 v1.1.0 工作分支的功能。

支持 Windows 10 2004（Build 19041）及以上和 Windows 11 x64。安装 [.NET 10 Windows Desktop Runtime x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 后直接运行 `SnapEdge.exe`。框架依赖型单文件使用系统运行时，无需安装程序或管理员权限。每个 Windows 会话只运行一个实例，再次启动不会增加按钮。应用在本地运行，不上传窗口信息、设置或图片。

<a name="guide-4"></a>

## 使用说明

| 操作 | 效果 |
|---|---|
| 左键单击或触屏轻点 | 按下时固定目标、时间和设置，松手确认保存 PNG。鼠标左键按住再松开也可以截图。 |
| 右键或触屏长按约 500 毫秒 | 打开设置。 |
| 移动约 8 DIP 或更多 | 取消这次截图并拖动按钮。即使移回原处也不会截图。松手后保存位置，默认吸附到左右边缘。 |
| 鼠标移入或触碰半隐藏部分 | 唤出按钮。单纯唤出不截图。空闲约 1.6 秒后再次尝试半隐藏，任务栏或相邻屏幕挡住边缘时保持完整显示。 |
| 双击托盘图标 | 打开设置。 |
| 右键托盘图标 | 锁定、选择窗口、解锁、打开设置或退出。关闭设置后悬浮球继续运行。 |

首次使用可直接轻点。默认保存到系统“图片”目录下的 `SnapEdge` 文件夹。默认启用客户区和近黑边裁剪、成功提示、自动吸附和半隐藏。亮度阈值为 18，颜色容差为 20。按钮大小默认为 62 DIP（48–96），透明度为 90%（45%–100%）。剪贴板、登录启动和手柄均默认关闭。

<a name="guide-2"></a>

## 截图目标与常见问题

**怎样确保截到指定的游戏？** 在游戏中右键或长按按钮，进入「常规 → 锁定当前游戏」。也可以点「选择窗口…」，按标题、程序、PID 和窗口句柄区分同一游戏的多个窗口。列表可以刷新。锁定后按钮上有小圆点，青色表示可用，橙色表示暂不可用或已失效，具体状态见托盘或设置。不要把启动器、游戏和 Magpie 缩放窗口当成同一个程序，选真正出画面的窗口。

- 跟随前台时，悬浮球优先使用当前有效外部窗口，必要时再校验最近一个目标。桌面、任务栏和 SnapEdge 自身不会成为目标。手柄没有最近窗口回退。
- 锁定时只捕获所选窗口，不激活、移动、恢复或隐藏它。最小化、隐藏或被系统标记为 cloaked 时暂停，恢复并通过身份校验后可继续。窗口关闭、重启或身份不再可信时锁定失效，须重新选择或点「跟随前台 / 解锁」。重启 SnapEdge 后默认跟随前台。
- 窗口跟踪每 150 毫秒采样一次。按下时重新选择目标，取帧时核对根窗口、进程和线程、可取得的进程创建时间及窗口销毁事件。已取得有效像素的任务不依赖后续窗口状态。

**轻触截的是哪一刻？** 取按下后本次 Windows Graphics Capture 会话交付的首个有效帧。游戏刷新和系统调度会影响时刻，无法回到按下前。应用不会常驻录屏或缓存历史帧。D3D11 设备可复用，每次捕获单独创建帧池和会话。画面不包含指针，按 BGRA8 读取，不缩放。启用裁剪时先按取帧时的几何裁掉窗口装饰，再保守检测连续近黑边。纯黑、暗场或证据不足时保留画面，客户区映射无法确认时报告失败。

**连点为什么出现忙碌提示？** 默认最多同时取 3 帧，共容纳 10 个请求，包含候选、在途、排队和正在写入的图片。像素预算为 384 MiB，每个请求按宽 × 高 × 4 字节 × 4 份估算，涵盖原图、两次裁剪副本和位图，取帧时可容纳中间缓冲。可同时容纳 10 张 1080p 或 3 张 4K 图。驱动、运行时与编码器另有开销，实际进程内存会有差异。满载时拒绝新请求，轻点确认才提示，已接收的任务继续完成。等一张写完后再试。

**保存、复制或退出遇到问题怎么办？** 保存失败会带上请求编号和时间，请检查目录权限、磁盘空间及盘符，不会改存其他位置。成功提示以写盘完成为准，可以关闭。启用复制时，较晚返回的旧截图不会覆盖更新的剪贴板结果。“截图已保存，复制失败”表示 PNG 仍可用。正常退出会停止输入、取消未确认手势、等待已确认任务并刷新设置。等待超过 8 秒时会显示剩余数量，可继续等待或明确放弃未完成的图片。强制放弃可能留下未发布的临时文件。

## 游戏配置与升级

1. 打开游戏后进入「游戏配置」，点「从当前游戏创建」。也可刷新运行列表后选窗口，或浏览 EXE。勾选「新配置启用『游戏 / 日期』归档」即可一步开通分目录保存。
2. 在顶部选择「全局默认值」或要编辑的游戏。编辑对象不会随前台切换。修改的项目覆盖全局值，显式关闭也算覆盖，其余继续继承。可按位置、外观、裁剪、输出和手柄分组恢复，或重置全部覆盖项。
3. 有匹配配置时，拖动只写回按下时该游戏的位置，包括显示器、停靠方向和相对位置。无匹配时更新全局位置。锁定期间使用锁定游戏的配置。登录启动、手柄总开关、槽位和适用范围为全局设置。
4. 以规范化的 EXE 完整路径匹配，忽略大小写。同名不同目录可分开设置，改窗口标题不会生成新配置。路径无法读取时使用全局值，不猜测同名进程。程序移动后可重新绑定，重复绑定会定位到原配置。删除配置只移除设置，改名只影响之后的截图。

设置文件为 `%LOCALAPPDATA%\SnapEdge\settings.json`。首次迁移 v1.0.1 前在原目录保留 `settings.json.v1.bak`，如已有不同备份则另取唯一名称。原目录、裁剪参数、外观、位置、提示、剪贴板和登录启动偏好继续有效，默认平铺、未锁定、手柄关闭。若读取失败、JSON 损坏、版本过新或备份失败，本次不会覆盖原文件。请退出后检查或恢复备份，再启动。未配置的前台窗口不会自动加入配置，锁定句柄、PID 和按键状态不会写入设置。

## 截图与归档

支持平铺、按游戏、按日期、按游戏再按日期。目录按游戏显示名命名，未命名时使用不带扩展名的 EXE 名，无法识别时使用“未识别窗口”。同名配置按稳定后缀分开。未建配置的程序使用 EXE 名加路径短摘要，避免记录窗口历史。日期目录使用 `yyyy-MM-dd`。预览不建目录，首次确认保存时才创建。

| 模板标记 | 含义 | 示例 |
|---|---|---|
| `{game}` | 游戏显示名 | 千恋＊万花 |
| `{exe}` | EXE 名，不带扩展名 | game |
| `{date}` | 本地年月日 `yyyyMMdd` | 20261229 |
| `{time}` | 本地 24 小时时分秒 `HHmmss` | 203045 |
| `{ms}` | 毫秒 `fff` | 123 |

所有时间取自触发时刻，跨午夜写入仍用原日期。默认模板 `SnapEdge_{date}_{time}_{ms}`。扩展名由程序补齐，模板不能包含路径、连续两点或未知标记。目录和名称会处理保留设备名、非法字符与长度，同名文件追加 `_1`、`_2` 等后缀。归档子目录不支持链接。使用「按游戏再按日期」时，示例路径如下。

```text
D:\Pictures\SnapEdge\千恋＊万花\2026-12-29\SnapEdge_20261229_203045_123.png
```

## 手柄

- 打开「手柄 → 启用 XInput 手柄截图」，选择任意手柄或槽位 1–4。默认仅对已有配置的前台游戏或有效锁定目标生效，也可允许任意有效前台窗口。设置在前台或录入中暂停手柄截图。
- 默认 `Back + RB`。点「录入组合键」，在同一手柄上按住 2 或 3 个不同按键，确认后生效。支持 A/B/X/Y、方向键、LB/RB、LT/RT、左右摇杆按下、Start/Back。按键顺序不限，两只手柄不能拼组合。LT/RT 达到 160/255 判为按下，降到 96/255 判为松开。
- 组合首次成立就截图。按住不连拍，组合键全部松开后才能再触发。启动、重连、切换配置或绑定时已按住的键必须先释放。可清除、恢复推荐组合，或让单个游戏继承、禁用或单独绑定。总开关关闭时停止轮询。已连接约每 16 毫秒采样一次，断开的槽位约每秒探测一次。
- 仅限 XInput 模式。游戏仍会收到组合键。程序不拦截按键、不注入游戏、不要求额外驱动。系统接口不可用时可继续用悬浮球。

## 兼容性与验证

悬浮窗沿用 Win32 免激活、PerMonitorV2 和显示变化重定位。当前仅使用 WGC，不支持 HDR 色调映射。受保护内容、独占全屏、部分旧引擎、驱动或缩放层可能返回黑画面或无法取帧，等待超过 6 秒会提示失败。v1.1.0 的 Windows 自建窗口、合成触摸、模拟手柄、性能样本以及未验证的设备见[验证记录](docs/verification-v1.1.md)。旧版曾在联想拯救者掌机和 Magpie 环境验证，本轮尚未在这些设备上复测。

## 本地构建与测试

需要 Windows x64 和 .NET 10 SDK。首次还原 NuGet 依赖需要网络。

```powershell
dotnet restore SnapEdge.sln
dotnet build SnapEdge.sln --configuration Release --no-restore
dotnet test SnapEdge.sln --configuration Release --no-build --no-restore
```

生成 Windows x64 框架依赖型单文件发布文件：

```powershell
.\scripts\publish-release.ps1
```

输出位于 `artifacts\release\SnapEdge.exe`。脚本不会打包 .NET 运行时，也不会生成安装程序。

GitHub Actions 会在分支推送和 Pull Request 上构建并运行测试。推送 `v*` 标签会运行发布流程，将 `SnapEdge.exe` 附加到 GitHub Release；标签中包含连字符时会标记为预发布版。

## 项目结构

```text
.github/workflows/          GitHub Actions 构建、测试与发布流程
src/SnapEdge.App/           WPF 界面、Win32 互操作、窗口捕获与文件保存
src/SnapEdge.Core/          截图生命周期、配置、命名、输入状态、窗口选择与像素裁剪
tests/SnapEdge.Core.Tests/  xUnit 回归测试与临时目录文件写入测试
scripts/                    Windows x64 发布脚本
```

## 开源协议

SnapEdge 使用 [Mozilla Public License 2.0（MPL-2.0）](LICENSE)。

---

<p align="center"><a href="https://github.com/100pangci">100pangci</a> &nbsp; · &nbsp; <a href="#project-top">↑ SnapEdge</a></p>
