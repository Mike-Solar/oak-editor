# Oak 桌面功能迁移核对表

对照基线为 Rust 提交 `6a3fa6bb8`。核对范围包括 [命令注册表](../../../crates/oak-app/src/actions.rs)、[全局派发](../../../crates/oak-app/src/app/actions.rs)、[面板派发](../../../crates/oak-app/src/panels/commands.rs) 和时间轴交互。注册表有 164 个动作，其中 18 项是两组数字键。Rust 有些动作只有菜单或工具状态，没有编辑实现。

表中“已接入”表示存在可调用的编辑路径。它仍需工程对照、平台测试和异常路径验收。覆盖率衡量代码执行情况，不能换算成功能完成率。

项目库条件重命名和删除需要 Quercus 迁移分支 `8e45b29` 或后续版本。
录音需要 Quercus 迁移分支的 `8cf1b47` 或后续版本。`Oak.SdkTests/audio-test.sh` 在独立 PipeWire 服务中检查合成信号、插入区间及撤销重做。

生成器放置需要 Quercus 迁移分支的 `1e607134` 或包含该修复的后续版本。旧库虽有操作码 17，但无法将节点创建加入片段的撤销组。使用 `Oak.SdkTests --graph <含音视频的测试素材>` 验证四类视频生成器及测试音的撤销、重做、修剪、重开、视频像素和测试音混音结果。

## 命令核对

| Rust 动作 | Avalonia 入口与限制 |
| --- | --- |
| NewProject、OpenProject、OpenFromLibrary、ProjectManager、NewSequence、NewFolder | 文件菜单和启动页。项目使用独立进程，项目库支持 SQLite 和 PostgreSQL。单击 SQLite 或 PostgreSQL 项目默认取得写锁并自动保存，右键可打开独立副本。新建项目默认放入当前或默认项目库，支持复制、显式导入 OVE 和将当前编辑另存为新项目。启动页可切回默认库，缺失时显式初始化，遇到残留恢复文件会停止。项目库右键可按需显示修改时间、时长、轨道、剪辑和素材数量，也可导出当前快照到新 OVE 文件、重命名库内名称或确认删除。本地库在重命名和删除前备份数据库，删除时同时检查 UUID、原名称、行 ID 和修订号。按项目取得 90 秒数据库写锁并备份，每 20 秒续租，按约 20 秒的恢复周期、Ctrl+S 和关闭时写回。数据库校验 UUID、行 ID 和日志修订号，冲突时停止写回并保留本地修改。保留显式导出与另存 OVE；另存为 OVE 后解除关联。锁冲突时可重试或打开独立副本。PostgreSQL 需 Quercus `06f7150` 或更新版本。远程库支持带锁编辑、导入、复制、详情、导出、重命名和删除，跨机验收待完成。详见[协作锁设计](collaboration-locks-v0.6.md)。 |
| SaveProject、SaveProjectAs、ClearOpenRecent、CloseProject、Exit、Revert | 可保存新副本、继续保存该副本、清空最近项目、关闭窗口。F12 还原已打开的 OVE 或最近保存的副本。关闭项目后在同一进程重建工作区，返回管理器；退出则关闭进程。 |
| Import、ImportSubtitles、ExportSubtitles、Export、ProjectProperties | 可导入素材和字幕、导出视频、音频、字幕、OTIO 和 FCPXML。时间线交换仅覆盖基础剪辑。 |
| CaptionTracks、ConvertText、SubtitleProperties | 有字幕面板和轨道样式。可将选中的无特效静态文字批量转到新建或已有字幕轨，原片段停用，可撤销。字幕导入支持选择已有轨或新建轨、按播放头偏移、预览目标轨和重叠分轨。 |
| Undo、Redo、Cut、Copy、Paste、PasteInsert、Duplicate、Rename、Delete、RippleDelete | 编辑菜单和键盘操作。联动音视频剪辑作为一次历史操作。 |
| SplitAtPlayhead、SpeedDuration、DefaultTransition、LinkUnlink、EnableDisable、Nest | 已接入。Ctrl+R 与 Rust 一样接受倍数或百分比，两版均无按时长反推速度的独立输入。 |
| SelectAll、DeselectAll、SelectAfterPlayhead、Insert、Overwrite | 时间轴和素材区按焦点选择，逗号与句号使用素材入出点。会拆散联动片段的覆盖会被拒绝。 |
| RippleToIn、RippleToOut、EditToIn、EditToOut、MoveInToPlayhead、MoveOutToPlayhead、NudgeLeft、NudgeRight | 支持波纹、滚动、普通修剪和逐帧微移。同一轨道有多个相互影响的切点时拒绝批量滚动。 |
| SetInPoint、SetOutPoint、ResetIn、ResetOut、ClearInOut、DeleteInOut、RippleDeleteInOut、Marker、RemoveMarker、SetWorkArea、ClearWorkArea | 已接入。素材范围与序列工作区独立。 |
| ZoomIn、ZoomOut、IncreaseTrackHeight、DecreaseTrackHeight、ToggleShowAll、FullScreen、FullScreenViewer、ThemeDark、ThemeLight | 支持时间轴和轨高缩放、全屏、主题切换。查看器保留深色背景。 |
| GoToStart、PrevFrame、PlayPause、PlayInToOut、NextFrame、GoToEnd、GoToPrevCut、GoToNextCut、GoToIn、GoToOut、ShuttleLeft、ShuttleStop、ShuttleRight、Loop | 查看器和播放菜单。需要按设备核验长时间播放、反向播放和音画同步。 |
| AddVideoTrack、AddAudioTrack、RemoveTrack、SequenceSettings | 序列菜单、轨头右键和序列属性面板。还可创建字幕轨。 |
| AudioGain50、AudioGain100、AudioGain200、AudioPanLeft、AudioPanCenter、AudioPanRight、AudioFadeIn、AudioFadeOut、AudioAddVolume、AudioAddPan、AudioProperties | 序列音频命令和检查器。音频效果链的节点表示仍有别于视频图。 |
| SeqCache、SeqCacheInOut、SeqCacheClear | 支持全序列或入出点范围的浮点画面缓存、Esc 取消和手动清除。超过 4 GiB 会先确认。当前仅保存一个区间，切换序列、重新载入或关闭查看器时删除。 |
| FocusProject、FocusSourceViewer、FocusProgramViewer、FocusNodeEditor、FocusInspector、FocusHistory、FocusCaptions、FocusTimeline、FocusEffectLibrary、FocusMulticam、FocusAiAssistant、MulticamWizard、MaximizePanel、ResetDefaultLayout | 窗口菜单、面板拖动、拆窗、反引号最大化。面板可关闭，从窗口菜单重新打开。关闭工程后在状态目录保存标签顺序、停靠分组、关闭状态、活动页和浮窗尺寸。再次打开工程时恢复，浮窗居中以适应显示器变更。无效布局回退默认值。 |
| PointerTool、TrackSelectTool、RippleTool、RollingTool、RazorTool、SlipTool、SlideTool、ZoomTool、HandTool、TransitionTool、Snapping | 时间轴工具选择器和快捷键。拖动、切割、框选、锁轨和撤销有回归测试。 |
| EditTool、AddTool、RecordTool、AddEmpty、AddBars、AddShape、AddSolid、AddTone、AddTitle、AddSubtitle | 已有标题和字幕入口。空片段（透明纯色）、彩条、形状、纯色可从工具菜单或视频效果库添加，也可拖到未锁定的视频轨，默认五秒。测试音约五秒，按序列帧率取整，至少一帧，要求帧率不低于 0.1 fps。将 1 kHz、−20 dBFS 立体声 WAV 保存到用户选择的新文件，并在播放头位置新建音轨放置。撤销保留源文件。X 选择关联片段并打开检查器，标题可直接编辑。A 在点击位置打开视频轨标题对话框。R 在音轨上请求录音，默认禁用输入。须在偏好设置选择输入设备并明确选择新文件后才启动输入。以设备采样率保存单声道 PCM16 WAV，最多 1 GiB，只插入完整帧，目标区间冲突时保留文件。 |
| UseProxyMedia、ProxySettings | 全局预览开关与逐素材代理状态独立。回放菜单和序列查看器右键菜单共用显示分辨率，按时间线尺寸选择完整、1/2 或 1/4。素材查看器独立设置。已用不同颜色的原片和代理验证两个查看器，支持批量开关和设置生成参数。代理和序列缓存优先使用项目路径，其次为全局缓存目录。 |
| SyncBySourceTime、SyncByWaveform、SyncByWaveformSpeed | 片段右键菜单。波形步长 50 毫秒，普通搜索最多分析开头 12 分钟，变速搜索最多分析开头 60 秒。低置信度、超出片源和会导致重叠的匹配不应用。 |
| MulticamSwitch1 至 MulticamSwitch9、MulticamSwitchNoSplit1 至 MulticamSwitchNoSplit9 | 多机位面板或时间轴选中多机位片段后使用数字键。Ctrl 加数字键只切换机位。 |
| Preferences、ActionSearch、Feedback、BugReport、About | 有设置、命令搜索、反馈、报告问题和关于。可重绑定 99 个有默认键的动作和 65 个 Rust 无默认键动作，使用 Rust 的 shortcuts 格式，支持导入导出。可枚举、刷新、选择和保存输入输出设备，输出设备缺失时回退到系统默认。启动更新检查使用 Rust 版的版本比较规则，可在常规设置关闭。Wayland 预览可选择 10 位自动输出或 8 位 SDR，重启生效。桌面后端仅有 8 位 SDR。X11 和未开启 ACM 的 Windows 支持按屏幕读取 ICC 或手动选取配置文件。Wayland、XWayland、macOS 和开启 ACM 的 Windows 交给系统管理显示色彩，macOS 暂不支持手动接管。可选择启动时恢复 SQLite 库或打开 PostgreSQL 连接框，仅允许保存无密码地址。 |

## 查看器和效果库

- 序列查看器右键菜单可切换帧率显示。优先统计呈现反馈，缺少反馈时统计已交付帧，悬停可查看来源。
- 颜色选择器可从素材和序列查看器取色。取色读取当前预览帧，按帧的 sRGB 或 BT.2020 PQ 编码转换回线性 ACEScg。PQ 参考白为 203 尼特。按 Esc 取消，点击有效像素提交一次修改。
- OpenFX 按插件声明的分组路径逐层展开。搜索时展开匹配项，清空搜索后恢复折叠状态。插件分组与渲染上下文分别读取。

## 命令之外的验收

- 以同一份工程核对素材、联动关系、字幕位置、效果参数、关键帧及保存再打开后的状态。单独记录 Quercus C ABI 无法表达的操作。
- Linux 原生 Wayland 和桌面 SDR 后端分别验证。Windows、macOS 的 10 bit、HDR 和 ICC 实机验收独立记录。
- 在没有 dotnet 的隔离环境解包并运行安装包，核对库、语言包、代理、输入和播放。不得用工作区的动态库代替包中库。
- 只有所有行为差异已关闭、交互与视觉回归通过、三平台验证完成后，才能将迁移标为完成。
