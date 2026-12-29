# SnapEdge v1.1.0 验证记录

2026-12-29，在 Windows 11 x64（Build 26200）本地运行。基线为 `origin/main` 的 `f0d9bcaa33b12f40752a2cd9926722e978e34847`。工作区初始干净，未发现适用的 AGENTS.md。使用仓库发布脚本能识别的本机 .NET SDK 10.0.403，在测试进程中把它放到 PATH 首位。原 PATH 下最高 SDK 为 9。未推送分支，无远端 CI 结果。

## 可重跑的检查

```powershell
dotnet --info
dotnet restore SnapEdge.sln
dotnet build SnapEdge.sln --configuration Release --no-restore
dotnet test SnapEdge.sln --configuration Release --no-build --no-restore
.\scripts\publish-release.ps1
Get-FileHash .\artifacts\release\SnapEdge.exe -Algorithm SHA256
git diff --check
```

基线测试 7/7。最终还原成功，构建 0 警告、0 错误，测试 97/97，0 跳过。单文件发布脚本检查输出只有 `SnapEdge.exe`，版本 1.1.0.0，目标 win-x64，`SelfContained=false`。生成的 runtimeconfig 引用 Microsoft.NETCore.App 与 Microsoft.WindowsDesktop.App 10.0。产物、原始日志、测试配置与截图均不纳入源码。

| 现有测试项目内的组 | 用例数 | 覆盖重点 |
|---|---:|---|
| BlackBorderDetector / PixelBufferCropper | 7 | 原始黑边检测与无缩放裁剪 |
| Settings | 14 | 全部旧字段、备份、重复读取、损坏与新版本保护、覆盖继承、切换和重叠保存 |
| Archive | 30 | 四种布局、模板和 Unicode、越界、同毫秒竞争、真实 NTFS 拒写、失败清理 |
| WindowSelection | 8 | 同进程双窗口、销毁、进程或句柄复用、恢复、输入范围、负坐标和不安全映射 |
| CapturePipeline | 22 | 帧和手势交错、单次提交、退出、裁剪、失败分类、容量、乱序剪贴板和跨游戏冻结 |
| PadPoller | 16 | 录入、两键与三键、扳机、槽位、重连与重启保护、异常恢复 |

用 `--filter FullyQualifiedName~CapturePipelineTests` 单独运行生命周期测试。时序由信号控制，等待上限只用于发现挂起。下面的计数把确认后才显示的繁忙记为拒绝，未确认就取消的候选只算取消。

- `OnePressOneOriginalFrame` 在按下后先等帧源开始，再分别交换交帧与松手的顺序。两次轻点都只取一次 A，松手前零写入，切到 B 后保存和复制的仍为 A。两种顺序分别配拖动、长按和丢失捕获，六次取消均无写入、复制或通知。共触发 8、确认 2、成功 2、取消 6、拒绝 0、失败 0。
- `SlowFirstWriteDoesNotDelayNewFramesAndDrainsFrozenRequests` 挂起首张写入后，另外两次实际进入帧源。核对画面编号、裁剪宽度、配置版本、跨午夜的时间、路径与最后复制的画面。容量设为 3。共触发 5、确认 4、成功 3、取消 1、拒绝 1、失败 0。释放写入前退出等待未完成，释放后在途数和预留字节均归零。
- `LaterGamepadSurvivesTouchDragAndOldFramesCannotRewindClipboard` 用独立手柄请求穿过未决触摸，触摸拖动取消后只留下该手柄图片。随后先完成新帧，旧帧仍写盘，不再写剪贴板。另有独立测试使写入、复制分别抛出异常，后续任务仍能成功。

## Windows 桌面与实际 PNG

使用独立进程的临时 `LOCALAPPDATA`、临时保存目录和带颜色与递增编号的自建窗口。通过系统鼠标事件、Windows 触摸注入和托盘回调驱动发布版。主屏 1920×1080，120 DPI（125%）。左侧副屏 3840×2400，192 DPI（200%）。测试期间未修改系统分辨率或用户开机启动项。

| 场景 | 实际观察 |
|---|---|
| 升级与单实例 | v1.0.1 形式的无版本 JSON 自动迁移为版本 2，备份逐字节一致。第二次启动退出码 0，首实例仍运行。 |
| 免激活与取帧 | 半隐藏移入后文件数为 0。红色 A 按下后延迟约 350 ms 再变蓝，松手前无输出，松手后 PNG 为 720×420，中心 RGB 为 218/57/37。按下与拖动未抢走 A 的焦点。 |
| 触摸注入 | 在已唤出的按钮上连续两次系统取消无新增图片。随后四次轻点增加四张，拖出去再拖回无新增，长按只打开设置。轻点和拖动后焦点仍在测试游戏。 |
| 锁定与配置 | 从当前程序创建配置并勾选游戏及日期归档。明确锁 A，实测同进程蓝色 B 为前台，点击后仍保存红色 A。最小化 A 时图片数不变，恢复后增加一张，销毁 A 后不增加。 |
| 托盘与重启 | 模拟双击托盘回调打开设置，右键菜单实际点击退出，退出码 0。重启后按钮顶边从拖动前的 452 恢复到拖动后的 552 物理像素。未保留锁定，前台 B 产出蓝色 PNG（37/63/215），仍按游戏和日期归档。此轮合计 8 张。 |
| 全屏、DPI 和屏幕切换 | 独立一轮把 720×420 测试窗口切至 1920×1080 无边框全屏后再还原。全屏 PNG 中悬浮球中心位置仍为游戏色。按钮跨屏从约 78 像素变为 125 像素，副屏拖动后仍能保存 720×420 画面，焦点未变。 |
| 另测真实 WGC 适配器 | 同进程双窗口，带装饰窗口在主屏的原帧 642×399 裁为 640×360，副屏 636×396 裁为 632×336。最小化及隐藏后可恢复，销毁重开后旧锁无效。该独立测量程序未取得 B 的前台权限，B 前台结论来自上述发布版。 |

## 延迟与压力

**真实 WGC** 使用当前捕获适配器、D3D11 设备、实际 PNG 编码器和临时磁盘目录。计时从调用捕获到可用 BGRA 像素，立即确认的总耗时包含取帧与 PNG 落盘。未计入手指停留和 WPF 事件派发。每种大小预热后顺序测量 8 次。表内单位为毫秒，给出中位数及最小至最大值。使用简单的纯色带编号画面，启用客户区裁剪，关闭黑边检测和复制。

| 样本 | 取帧 | 立即确认至保存 | 顺序测量时进程工作集 |
|---|---|---|---|
| 1920×1080 | 28.3（23.8–33.9） | 67.8（61.3–76.6） | 119–152 MiB |
| 3840×2160 | 45.0（31.1–56.2） | 175.3（156.5–185.1） | 203–267 MiB |

初测每次创建 D3D11 设备时，1080p 捕获用时约 211–254 ms。复测时复用支持多线程保护的硬件设备，仍然每次新建捕获项、会话和帧池。以下两行使用实际 WGC，每次间隔约 55 ms，均确认 10 次，无取消、无其他失败，停止时排空。峰值为采样值，其中包括申请字节前已入场的请求。

| 连续触发 | 成功 | 忙碌拒绝 | 采样在途峰值 | 突发时工作集采样 |
|---|---:|---:|---:|---:|
| 1080p × 10 | 10 | 0 | 2 | 131 MiB |
| 4K × 10 | 7 | 3 | 4 | 363 MiB |

**模拟像素与人为慢写入** 用内存生成 BGRA，按真实尺寸预留，每次等到像素就绪即发起下一次。用信号阻塞首张保存入口，触发并确认 12 次后请求退出，释放信号，执行实际裁剪、编码和落盘。此处的准备时间仅测分配、填充和调度，不能解释为 WGC 延迟。每轮 0 取消、0 其他失败。工作集是整个测量进程的采样，包含运行时，两个场景顺序执行。

| 样本 | 准备像素 | 成功 / 拒绝 | 保留任务峰值 / 预留字节 | 放行至排空 | 工作集峰值 |
|---|---|---|---|---|---|
| 1080p | 1.6–27.3 ms | 10 / 2 | 10 / 331,776,000 | 538.0 ms | 217 MiB |
| 4K | 5.6–13.0 ms | 3 / 9 | 3 / 398,131,200 | 312.5 ms | 338 MiB |

**手柄轮询** 在独立 Release 测量进程中运行服务与 WPF Dispatcher。每轮预热 3 秒后测 15 秒。CPU 时间为整个测试进程的粗粒度读数。关闭时 API 调用 0、CPU 0 ms。系统 XInput 未连接时每槽 15 次、CPU 62.5 ms。模拟一个空闲连接时槽位 1 读取 938 次（约 62.5 Hz），离线槽位各约 15 次、CPU 156.2 ms。另用模拟源驱动 WPF 录入、清除、继承、按住后重启和缺失 API 的提示。

## 边界与最短复测

- 实体掌机、手指、电容屏和真实手柄未验证。打开一个游戏配置，手柄设为 XInput 模式，按住 Back + RB 两秒应只有一张。保持按住并断开重连，松开后再按应再得一张。手指按住同时触发手柄，再拖动取消手指请求，应只留手柄图。
- 真实游戏、Magpie、独占全屏和系统分辨率切换未验证。分别选择实际游戏及缩放层，核对标题、颜色和焦点，切换桌面与全屏分辨率后检查按钮可见、位置和 PNG 尺寸。断开副屏应回到可用屏幕。
- Windows 10 2004、实体设备睡眠恢复、真实剪贴板占用、磁盘写满和长时间内存趋势尚未验证。可在专用环境开启复制并占用剪贴板，核对 PNG 留存及复制失败提示。模拟慢盘超过 8 秒后退出，核对剩余数量、继续等待和主动放弃两条路径。已验证信号阻塞和正常排空，未实测超时弹窗操作。
- 未创建 PR 或触发远程 CI。所有回归用例都在解决方案已有测试项目中，现有 Windows CI 命令会自动运行。

## v1.1.0 发布前复核（2026-12-29，UTC+8）

以上各节是同日较早一轮的原始记录，起点为 `f0d9bca`，包括当时的性能数据与未推送状态。本轮于 23:15 开始，以 `origin/main` 的 `3a52cd4c357a7ed72f47dbd4e7f3ffc764453837` 为基线。旧 [Windows CI](https://github.com/100pangci/SnapEdge/actions/runs/52539792812) 和本地基线各通过 97 项，0 失败、0 跳过，构建 0 警告、0 错误。

### 复现与自动化回归

在基线的临时副本中仅替换窗口输入和可用性来源，用原来的应用刷新、定时发布和轮询路径重现 R1、R4。R2、R3 和 R5、R6 通过旧 DLL 的 STA 控件及窗口入口重现。新版测试依赖新增的快照、时钟与输入接口，不能原样编译到旧版。下表列出旧版的实际表现，以及在新项目 `tests/SnapEdge.App.Tests` 中验证的结果。

| 编号与测试名 | 复现顺序及旧行为 | 修复后断言 |
|---|---|---|
| R1 · `ActiveRefreshBetweenTicksRestoresFirstGameImmediately`、`ObserveDoesNotPublishOrConsumeNextChange`、`FirstTickRestoresButtonAndLockIndicatorUsesSameWindow` | 发布 A，主动应用 B，两次采样 A，原手柄范围仍在 B。 | 首次采样即恢复 A 的实际窗口位置、透明度、状态、配置和组合键。另查锁定状态点的显隐及颜色。B 无配置时也恢复。旧输入丢弃，改标题和重复采样保留就绪，单独观察 B 不吞通知。已按下的 B 截图仍按原配置写入和复制。 |
| R2 · `ReusedEditorCreatesOnlyTheRefreshedGame`、`FailedLockBlocksCreationUntilRestoreOrReselection`、`RecentGameIsRevalidatedWhileSettingsHasFocus`、`CreateRechecksIdentityAndKeepsManualSelectionIndependent` | 从 A 打开设置，切到或锁定 B，原候选仍显示并创建 A。 | 编辑对象和草稿仍为 A，候选及路径更新为 B。点击时有变化先提示。覆盖最小化、关闭、恢复、改锁、解锁、路径不可读、手动选择、同名不同目录与规范化去重，核对 JSON 重载清单。 |
| R3 · `TemplatePrefixesNeverReachSettingsOrPng`、`ValidTemplateCommitsOnlyAtTheEditingBoundary`、`CancelInvalidPasteAndLateBlurPreserveInheritance` | 全选后逐字键入 `CG_{bad}`，在 `CG_` 时交付保存事件，旧值已经被前缀覆盖。 | 对全局、继承和显式覆盖分别检查内存、临时 JSON、重载和实际编码的 PNG。前缀期间和离开后仍用 `SnapEdge_`。合法模板在 Enter、失焦、切换及关闭时提交，得到 `CG_203045_123.png`。取消、恢复默认、恢复继承及迟到失焦不会串写。 |
| R4 · `UnavailableLockReportsOncePerChordWithoutCapturing`、`LockLostAtDeliveryRequiresReleaseAndDestroyedLockNeedsReselection`、`ChangingLockBindingOrForegroundDropsQueuedChords`、`PausedDisabledAndReconnectedPadsCannotReplayFailure` | 锁 A，前台 B，最小化 A 并刷新。旧版作用范围为空，按组合的触发掩码为 0。 | 模拟 XInput 经真实轮询器、派发器和应用会话。最小化或销毁后每次完整按下只报一次相应原因，零取帧、建目录、保存和复制。测槽位、部分释放、恢复、重新选择、派发前失效、暂停、禁用、重连及旧事件淘汰。 |
| R5 · `DragBeforeNextSampleUsesPressedGame`、`DragKeepsOriginalOwnerOrDiscardsObsoletePosition`、`TuckedTouchCanDragForNewGameWithoutStartingCapture` | 已显示开启吸附的 A，在采样前切到关闭吸附的 B，按下并拖过 8 DIP。旧版把 B 的横向比例记成了 0。 | 用正式按下入口验证两个方向的开关组合。只有 B 的位置改变，取消、删除、重绑均不写回。拖动中切 C、锁定优先和半隐藏唤出均按原手势处理，零保存和复制。 |
| R6 · `InterruptedSnapUsesLatestEndpoint`、`InterruptedSnapRecalculatesForChangedPixelSize`、`NewGameDragTakesOverInterruptedSnap`、`TouchHoldOpensOnceAndMouseHoldStillCaptures` | 在 140 ms 动画的 60 ms 处轻点，旧 HWND 停在 X=116，左端应为 0。 | 轻点保存一张，拖动或取消零张。检查左右两侧、半隐藏开关、换游戏和模拟 96/192 DPI 物理尺寸变化。实际读取 HWND 坐标并核对 JSON 重载后新窗口位置。触摸在 499/500 ms 边界只开一次设置，鼠标长按仍截图。 |

新项目用 STA 线程和 WPF Dispatcher，窗口事件及计时器回调在指定顺序执行。150 ms 采样、140 ms 动画及 500 ms 长按用模拟时间推进，300 ms 延迟保存由测试在指定字符处调用实际保存服务。截图源用合成帧，记录通知和复制回调。原有 Core 的 97 项同步回归，覆盖双窗口身份校验、取消与迟到帧、慢写入、容量、独立手柄请求、剪贴板顺序、退出排空、迁移备份和坏配置保护。

### 本地构建与实机结果

Windows 11 x64 Build 26200，.NET SDK 10.0.403。按本页开头的命令执行还原、Release 构建、测试、发布和差异检查。构建 0 警告、0 错误，Core 97 项及 App 42 项全部通过，合计 139 通过、0 失败、0 跳过。发布脚本只生成框架依赖的 win-x64 单文件 `SnapEdge.exe`，FileVersion 为 `1.1.0.0`。本地提交前构建为 27,131,151 字节，SHA-256 为 `038DBCCD1E8B15BFFF48B45F1626AB91251D2D568F68410DDCCFCA02926803D5`。此处哈希只标识本地测试文件，正式附件另行下载核验。

使用隔离的 `LOCALAPPDATA` 与临时截图目录，关闭实际剪贴板写入和开机启动。用不同目录的同名测试程序分别创建红 A 和蓝 B，A 进程另有绿 C。用鼠标、UI Automation 和真实 WGC 取图，核对 540×320 PNG 的中心 RGB。

- 旧单文件在 69.7 ms 内完成 A → B → A 后，650 ms 后按钮仍在 B。新版在 31 ms 内完成同样切换，约 166 ms 观察到按钮回到 A，保存的是按下时的蓝 B（37/63/215）。
- 从 A 打开设置后切 B，再次右键唤起同一设置窗口，编辑对象仍为 A，创建的是 B。模拟从 `C` 输入到 `CG_{bad}`，在 `CG_` 暂停 410 ms。旧版实际生成 `CG_.png`。新版失焦和重开后继承未变，第一次蓝图使用 `SnapEdge_`，有效提交后使用 `CG_`。
- 同进程 C 在前台，锁 A 时两次保存红图（218/57/37），中间最小化 A 时没有新增图片，恢复后仍可截 A。解锁后保存绿图（40/176/72）。该组含前述两张蓝图，共 5 张，正常退出码 0。
- 独立 PerMonitorV2 测试进程在双屏驱动相同 Release 代码，用可控输入点、时钟和模拟帧源核验真实坐标。主屏 120 DPI 宽 78 像素，左副屏 192 DPI 宽 125 像素。单次跨屏移动到 (-2560, 768)，按钮左上角为 (-2622, 706)。60 ms 时 X 为 -3612，轻点确认一次，动画最终停在 X=-3840。此项覆盖 HWND 和 DPI，未用它测量 WGC 延迟。
- 本轮发布版的拖动与动画中断由上面的可控 WPF 测试覆盖。真实鼠标和系统触摸的补充桌面回归在遇到外部输入时会暂停，未完成的步骤不计为通过。

### 覆盖边界

本机四个 XInput 槽位均未连接，手柄测试使用模拟来源。未使用实体掌机、真实触屏、实体手柄、真实游戏或 Magpie 缩放环境，未复测 Windows 10、独占全屏、断屏和系统睡眠恢复。系统剪贴板未改写，顺序与失败处理使用可控回调验证。未重测原记录的压力及性能样本。此节只记录提交前验证，不包含后续远程检查或正式附件结果。
