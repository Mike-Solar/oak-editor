# Oak 桌面端迁移到 C# 和 Avalonia

起点为 Oak 6a3fa6bb8 和 Quercus 14c817c。旧版持续可构建、可回退。第一阶段只做验证，达到显示验收条件才启动编辑器替换。时间按可运行的里程碑评估，每阶段记录实测、已知差异与下一步，避免以代码量或日期代替验收。

## 交付与边界

* 最终用户无需安装 dotnet、共享框架、SDK、Mono 或开发工具。按 RID 发布 NativeAOT 原生可执行文件。构建机可使用 .NET 10 SDK。逐平台验证无 CoreCLR、hostfxr、JIT 依赖，记录随包携带的原生依赖、许可证和调试符号。自包含 JIT 只能用于诊断。NativeAOT 包含静态链接的运行时支持和 GC。
* Oak.Editor 管理窗口和编辑交互，Oak.Controls 承担时间轴、图和控件，Oak.Application 持有文档会话、命令和状态，Quercus.NET 提供可独立发布的托管 SDK，Quercus.Native 从公开头文件生成原始声明。平台呈现模块仅处理公开窗口系统接口。编辑器不能引用 Rust crate、私有 Rust 类型、内部项目文件或专用桥接库。
* SDK 只能使用随发行包提供的头文件、库和文档。每个 ABI 缺口建 Quercus 任务，带最小 C 复现、C# 复现和修复测试。在 Quercus 完成版本化接口后更新消费包。保留 Rust worker、CLI 和插件进程，插件不在 AOT 进程内动态加载托管程序集。禁止用命令行工具绕过缺失的编辑 API。
* 在独立工作区比较新旧应用。测试用库来自 SQLite 一致性备份，旧格式只读打开，写入测试副本。任何升级先备份并验证恢复，禁止两个版本同时写同一个库。配置分命名空间，支持指定数据库路径，迁移工作区前保留旧布局。

## M0 显示可行性（硬门槛）

1. 用真实发布库，通过 C# 调用 C ABI。验证 sRGB、Display P3、BT.2020 到 XYZ 的独立参考值、PQ 和 HLG 已知值与往返、透明度、非有限数据。分别验证颜色变换数学、OCIO 配置和显示 ICC，避免双重校色。Wayland 用内容描述交由合成器，X11 由应用套用 ICC，验证没有描述支持时明确退回 sRGB。
2. 原生 Wayland 下验证 SDR 界面和独立视频面。先以 wl_shm XR30 验证 1024 级数据、色彩描述 ready 和实际呈现反馈，再验证 Avalonia 中嵌入、同步缩放、弹窗遮挡、裁剪、拖拽与跨屏。独立窗口成功仅证明协议可用。原生 Wayland 绑定失败时记录缺口，不能把 XWayland 结果计入。
3. 验证 Quercus 真实帧，优先公开的 GPU 资源共享或引擎呈现接口，明确设备、格式、色域、传递函数、同步栅栏、释放线程与丢帧。禁止 C# 解引用 Arc 或 wgpu 对象。现有 take_texture 需要 Rust 所有权语义。先以公开 CPU 路径对照，测 GPU 路径是否有 8 位中间面。若需增加接口，先做 C 调用者测试。
4. 确认设备 EDID、合成器、输出模式与连接器 HDR 元数据，验证切换前后恢复。窗口提交 10 位像素、链路输出位深、面板响应分别记录。验证 SDR 灰阶、P3 原色、PQ 100/203/1000 nit 测试块、HLG 和高光滚降。通过采集设备验证链路码值，用色度计验证亮度和白点，不能据截图推断物理输出。无设备或协议未通过时标为未验证。默认禁用高亮全屏测试。
5. 按相同工程、帧率、分辨率和缓存状态做 Rust 对照，记录帧生成、上传、合成、呈现的中位与 P95、丢帧、音画偏差和峰值显存。测 1080p30 与 4K60、双查看器、定位和 30 分钟播放。暂定 1080p30 持续预览时合成新增开销 P95 小于 3 ms、音画差不超过一帧，另列引擎本身超时。显示实测、嵌入和无运行时启动全部通过后再进入 M1。

## 迁移批次和验收

| 批次 | 依赖 | 开发和验收 |
| --- | --- | --- |
| M1 公共 SDK | M0 | 从真实 SDK 版本和可导出符号开始。覆盖布局、枚举、布尔值、size_t、UTF-8 字节长度、可空指针、数组、引用计数、SafeHandle、回调取消和任务终止。按各架构用 C sizeof/offsetof 与托管对照。编辑失败禁止盲重试。序列格式撤销下沉 Quercus，保证同栈。 |
| M2 桌面基础 | M1 | 编译绑定和源生成序列化，逐项处理 AOT 和裁剪警告。先实现新建、导入、保存副本、重开、历史、自动保存、异常恢复、菜单、键位、焦点和多语言。验证 Unicode 路径和旧数据库。 |
| M3 主界面与监看 | M2 | 依 design 三图在 1600×900 逻辑尺寸重建三栏，主图及节点图固定字体与比例做分区图像差异测试。保留多机位、字幕、示波器、标签滚动、工具提示与无障碍。双查看器共用帧和音频时钟，切换、定位、关窗无残音。 |
| M4 剪辑 | M3 | 全宽时间轴、代理、波形、缩略图、分轨选择、K 目标切割、链接组预览和提交、吸附、修剪、滚动与多机位。真实键鼠事件及触控板测试，撤销重做后对照图结构。 |
| M5 效果和字幕 | M4 | 检查器和节点图共用命令。拖放、改线、仅删边、断开保存、参数跳转、关键帧、音频链、文字编辑、字幕多轨定位与导入导出。验证 OFX 参数、交互覆盖、插件崩溃隔离。 |
| M6 工具与交付 | M5 | 项目交换、导出预设、后台任务、代理进度和取消，AI 与扩展宿主按原协议回归。完成打包、升级、回退、监控和发行签名。 |
| M7 切换 | M6 | 同工程新旧对照通过，无阻断缺陷，旧版可恢复，先提供并行安装的测试渠道。切换默认程序与文件关联须单独发布决定。 |

## CI 和发布门槛

* Linux x64/arm64、Windows x64、macOS arm64 分别在原生环境构建。保留现有发行架构，检查 Arch、Debian、openKylin、Fedora、Windows 和 macOS 安装包。锁定依赖与 SDK 版本并校验来源。只允许构建机下载依赖。
* 不带 Rust 工具链或 Quercus 源码的消费者 CI 使用预构建库。C ABI 测试和托管集成测试共享同一份样例数据。每个动作标注覆盖、替代或不适用原因。用真实动态库执行，禁止 mock 掩盖缺口。
* 在无 dotnet 的干净系统离线安装和启动，验证动态库搜索路径、插件目录、字体、编解码器、更新和卸载。记录 NativeAOT 警告及例外理由。发布前以签名制品重复验证。
* 保存每次硬件测试的合成器、GPU、驱动、显示配置、色彩与位深实际协商结果。普通 CI 只报告软件结果，硬件未连接不能算通过。故障时停止该阶段，保留 Rust 发行渠道和可复现记录。

## M0 复现和阶段结果

在 Linux x64 准备 .NET 10 SDK、clang、Wayland 开发包、wayland-protocols、pkg-config、FFmpeg 命令和预构建的 Quercus 动态库（本次测试基于 [ac1a6b5](https://github.com/OakVideoEditorCommunity/quercus-engine/commit/ac1a6b5a26fa5924277214804d15670d86b054aa)，使用静态 FFmpeg）。迁移分支保留旧版编辑器原有的子模块版本。指定库的目录后运行下列命令。最后一个参数可省略，省略时跳过 ICC。仅对 P3 D65 γ2.2 矩阵配置设置 `OAK_TEST_P3_G22=1`，额外检查中灰和 sRGB 红色变换。桌面测试只在显式开启时运行，会短暂显示小面积 HDR 测试块。脚本不改变显示器设置。

```sh
cd dotnet/Oak.DisplayProbe
export LD_LIBRARY_PATH=/path/to/quercus/lib
OAK_TEST_WAYLAND=1 ./verify.sh /path/to/display.icc
```

2026-12-19 在 Arch Linux、KDE Wayland、RTX 5070 Ti、驱动 620.85.02 和 DP-3 AG275UXM 上测试。结果只覆盖这台机器。

* Avalonia 12.2.2 和 .NET 10 NativeAOT 的可执行文件在 bubblewrap 隐藏系统与用户 dotnet 目录、PATH 和 DOTNET_ROOT 指向空路径的情况下启动，调用公开 C ABI 并打开窗口。仍需随包提供 Quercus、Skia、HarfBuzz 及系统依赖。
* sRGB、P3、BT.2020 红原色到 D65 XYZ、PQ/HLG 1024 级往返通过。OCIO 默认配置加载 P3 D65 γ2.2 矩阵 ICC，中灰、红色参考点通过，灰阶单调，透明度最大误差约 0.0000116，舍入到 10 位时未变。该 ICC 依据标称参数生成，未用仪器校准。
* 用 FFV1 GBRP10LE 无损灰阶测试 CPU 解码。原版 14c817c 的静态 FFmpeg 构建只保留 256 级。Quercus 的 fix/high-depth-rgb-decode 分支通过全部 1024 个码值的 RGB 对照。测试帧仅首行采用解码像素，其余区域为低亮度背景和 PQ 100、203、1000 nit 码值 520、594、769。
* KWin 在 SDR 与 HDR 模式下都接受独立 XR30 窗口的四种描述并返回 presented。srgb 和 p3 模式使用对应原色和 γ2.2，另两种为 BT.2020 PQ 和 HLG。HDR 时 DRM 连接器为 BT2020_RGB，HDR_OUTPUT_METADATA 含 PQ 标记。测试后已恢复 SDR 和原 ICC。呈现回执无法证明物理链路每通道位数或面板亮度。
* 标准 Avalonia Wayland 窗口公开句柄为空，160×40 的 NativeControlHost 未触发创建回调。window 子命令报告观察值，成功退出只表示窗口能启动。备选实验由原生平台层持有顶层窗口，使用 Avalonia 离屏绘制 SDR 控件，视频由独立的同步 wl_subsurface 接收 XR30。已验证 SDR 桌面下四种描述和 HDR 桌面下解码 PQ 测试帧的子表面呈现反馈。检查了 SDR 缓冲区背景和文字像素。该实验只展示静态布局，尚无输入转发和实时 UI 合成。
* M0 尚未通过。需验证真实交互、缩放、弹窗与多屏，GPU 资源共享和长时回放，补测缺少色彩协议时的回退、链路与面板。不可将独立窗口或离屏合成结果当作 Avalonia 原生宿主支持。保留原编辑器。

### 原生 Wayland 嵌入补丁

在 [Avalonia #22223](https://github.com/AvaloniaUI/Avalonia/issues/22223) 的讨论中，维护者指出 UI 线程借用父窗口指针可能导致重连时悬挂或死锁。针对 12.2.2 提供实验性补丁 `dotnet/WaylandBackend/subsurface.patch`。专用控件只传递布局、工厂和帧请求。Wayland 工作线程在父窗口提交前更新子表面，空闲时可以单独刷新，断开时先释放呈现器资源。输入通过空输入区交给父窗口。应用回调不得等待 UI 或更改 OpenGL 上下文。

```sh
cd dotnet/Oak.WaylandProbe
# 可选，指向包含 12.2.2 标签所对应提交的本地 Avalonia 仓库
export AVALONIA_REPO=/path/to/Avalonia
export LD_LIBRARY_PATH=/path/to/quercus/lib
./verify.sh /path/to/display.icc
```

未指定 AVALONIA_REPO 时使用固定提交源码归档。脚本在独立目录应用补丁，使用上游生成器、签名文件和对应版本的运行库编译后端。原有 Oak 不依赖此补丁。验证会弹出临时窗口，保持桌面显示设置。协议日志位于本地 artifacts，不随源码分发。

在同一台机器上，普通 Avalonia 顶层窗口同时承载 P3 和 BT.2020 PQ 视频面。SDR 和 HDR 测试均完成 4 次创建、4 次释放、14 次绘制和 12 次呈现反馈。测试覆盖 150% 缩放、窗口变宽、隐藏恢复、移除重挂、空闲刷新与半高矩形裁剪。反馈计数受合成器合帧影响。原生嵌入可行，开始独立于显示的 SDK 验证。实验只复用静态共享内存缓冲区，未验证跨屏、合成器崩溃重连、GPU 视频、长时间播放和物理输出精度。原生子表面位于普通控件上方，浮层需另测。暂不替换现有 Rust 主程序。

### M1 项目与视频序列验证

`dotnet/Quercus.NET` 从 SDK 头文件提取第一批 16 个函数，使用 LibraryImport 和 SafeHandle 管理编辑会话、项目和借用参数。会话要求单线程使用。VideoSequences 仅列出有视频参数的序列。SetVideoFormat 直接调用公开接口，尚未接入可撤销命令，不能直接用于正式编辑操作。

```sh
export QUERCUS_INCLUDE=/path/to/sdk/include
export QUERCUS_LIB=/path/to/sdk/lib/quercus
./dotnet/Oak.SdkTests/verify.sh
```

测试先比较重新生成的声明，编译独立 C 消费者核对 Rational 的字段布局和返回值，再执行 NativeAOT 程序。使用临时项目验证 Unicode 序列名、4K 分数帧率、保存重开、无效参数、线程和释放后访问。实际用户数据库没有参与。剩余工作包括非视频序列、编辑撤销、存储错误、版本兼容、回调和并发测试。

子表面探针使用独立队列，初始化等待颜色描述的次数有限。若合成器回复过慢会报告失败，需要结合协议日志区分超时和功能不支持。验证构建未修改 Avalonia 官方包。准备发布前仍需上游评审或确定补丁维护策略并核对第三方许可证。

### M0 Vulkan 持续呈现与故障恢复

在 Linux x64 需要 Vulkan 驱动和开发文件、libplacebo、Wayland 开发包、KWin、qdbus6、kscreen-doctor、dbus-run-session、Python 3 和 FFmpeg。先按上文配置 Quercus 动态库路径。运行下列测试不需要重启当前桌面。测试使用独立 D-Bus 会话、临时配置和两个虚拟输出。重连测试只会终止脚本创建的 KWin。

```sh
cd dotnet/Oak.WaylandProbe
OAK_ISOLATED=1 ./verify.sh
./build-gpu.sh
./fixtures.sh
python3 test-playback.py
./isolated.sh cross 30
./isolated.sh reconnect 30
./isolated.sh steady 60 90
./isolated.sh stream 30 1800
```

* 每次运行都打印独立证据目录。environment.txt 记录系统、驱动和库版本，outputs.json 记录输出设置，client.log 包含生命周期和呈现回执。流畅度测试应单独运行，大型编译、换页和驱动负载会影响结果。跨屏测试开启 Wayland 协议跟踪。
* 每段素材为 12 帧循环的 10 位 RGB FFV1 测试图。steady 首次使用时上传并复用 GPU 纹理，stream 在后台通过 Quercus C ABI 逐帧解码，用有界队列预取，逐帧校验红通道后上传。两种模式都用 libplacebo 和 Vulkan WSI 呈现，目标为 HDR10 PQ 的 rgb10a2。CPU 支持 F16C 时检查全部 1024 个输入码值通过半精度中转可恢复，否则使用 F32。此路径仍需 CPU 缓冲区，不代表引擎 GPU 资源零拷贝。
* 首帧提交后开始计时。呈现数来自子表面上的 wp_presentation，区分计划帧数、提交帧数和呈现帧数。回执统计从第二次呈现起测间隔。持续测试要求至少呈现 94% 的计划帧和 97% 的提交帧，最长间隔不超过 100 ms，结束时最后一次呈现不早于 250 ms 前。流式测试还要求内容滞后不超过一帧。重连单独检查新旧连接都实际呈现且配对释放。
* upload_cpu、acquire_cpu、render_cpu、submit_cpu 是工作线程的分段耗时，包含调用中发生的等待。last_shader_gpu 来自最近一次可用的异步着色器采样。end 行的 P95 是预热两秒后的工作线程提交时长。以上均不能代替端到端延迟或物理屏幕测量。
* 实测环境为 RTX 5070 Ti、620.85.02 驱动、KWin 6.8.4、libplacebo 7.387.0。跨屏时父子表面都从 Virtual-0 进入 Virtual-1 并返回，窗口缩放为 100% → 150% → 100%，三个时段均有回执。一次测试呈现 481/484 帧。强制终止隔离 KWin 后同一进程重建交换链，两个连接各创建和释放一次，呈现 415/419 帧。4K60 缓存播放 90 秒呈现 5388/5396 帧，最长间隔 83.33 ms。机器只接了一台实体显示器。
* 修复了 Vulkan 已提交后宿主重复提交导致全部回执被丢弃、重连时光标主题与托管代理重复释放、复用仍在传输的缓冲区三个问题。并发压力测试曾出现 183 ms 到 2167 ms 的停顿，须保留失败记录。实体桌面锁屏时未获得绘制回调，不计入通过。隔离回归验证了双子表面裁剪、缩放、隐藏恢复和销毁。

### M1 解码、项目库与语义编辑

使用 Quercus 迁移分支的 ed0d356 或兼容构建。项目库测试只创建临时数据库。已有数据库的 IsLibrary 检查只读，OpenLibraryProject 通过指定路径和项目 UUID 打开工作副本，底层存储可能升级数据库。保留原始文件与 WAL 的一致备份。尚未将现有用户库切换到新程序。

SDK 的 verify.sh 生成 C 和 NativeAOT 两边的布局输出并逐行比较，覆盖 72 项尺寸和偏移。测试验证解码器关闭后帧仍可读、读取期间并发释放、非顺序定位、中文路径、导入、订阅取消、失败不重试和序列属性的单步撤销与重做。属性编辑走 editor_edit，Quercus 在历史锁内记录此次修改的字段。历史栈属于进程，切换项目时必须划清边界。仍需覆盖后台任务取消、不同版本库和多工程并存。保留现有 Rust 入口。

### 播放时钟复测与 M2 恢复

初版使用 UI 定时器驱动视频，压力下曾出现约 800 ms 的呈现间隔。改用独立时钟请求 Wayland 工作线程提交。用 `./isolated.sh busy 30` 阻塞 UI 1.2 秒，期间仍提交 36 帧。用 `./isolated.sh close 30` 检查播放中关闭的退出状态。

| 测试 | 呈现 / 提交 | 结果 |
| --- | --- | --- |
| 1080p30 逐帧解码 30 分钟 | 53999 / 54000 | 最长间隔 66.67 ms，内容滞后 0 帧，上传至提交 P95 3.76 ms |
| 4K60 纹理复用 90 秒 | 5393 / 5398 | 最长间隔 66.67 ms |
| 隔离双输出往返 | 482 / 484 | 三个阶段均有呈现 |
| 隔离合成器重启 | 422 / 425 | 两次连接分别呈现 105、317 帧 |
| 实体 DP-3 桌面逐帧解码 20 秒 | 601 / 601 | SDR、150%、保留 P3 ICC，含初始画面 |

实测使用循环测试图，尚缺双实体屏、音画同步和仪器测量。重连只覆盖测试进程与隔离的 KWin。

恢复采用 quercus_editor_save_to_bytes 捕获完整会话，普通 project 快照会遗漏标记和工作区。RecoveryJournal 在编辑线程按间隔写入独立的 .ove，用同目录临时文件和原子替换，失败后可重试。另存副本拒绝覆盖。默认保留恢复文件，只有明确干净关闭才丢弃。dotnet/Oak.SdkTests/verify.sh 同时验证 C 与托管调用。

### M2 单工程窗口

在 Linux x64 构建机指定迁移版 QUERCUS_INCLUDE 和 QUERCUS_LIB，安装 .NET 10 SDK、NativeAOT 工具链、FFmpeg。隔离测试还需要 KWin Wayland 和 dbus-run-session。

```sh
cd dotnet
./Oak.SdkTests/verify.sh
./Oak.Editor/publish.sh
env -u LD_LIBRARY_PATH ./Oak.Editor/smoke.sh 'Oak.SdkTests/artifacts/解码 🎬.mkv'
./Oak.Editor/artifacts/aot/Oak.Editor
```

* 发布目录包含原生可执行文件、Quercus、Skia 和 HarfBuzz。启动时仍依赖系统图形、音频和编解码相关原生库。当前为本机验证产物，分发前还需许可证与符号拆包检查。
* 每进程只打开一个工程。新建或读取 .ove 副本，导入素材，选择序列修改属性，另存到新文件。历史沿用引擎语义，创建序列本身没有撤销项。素材按根文件夹递归读取，忽略已撤销的游离节点。序列仍枚举整个项目图，兼容未挂载序列的旧工程。
* 每 20 秒检查是否需要保存恢复点，关窗前再同步一次。未应用的输入须先应用、新建或放弃。恢复列表来自独立的 XDG 数据目录 oak-nativeaot/recovery，恢复旧快照不会删除原件。恢复目录清理、旧库写入和多工程切换仍待实现。
* 冒烟测试在隔离桌面上启动三个独立 NativeAOT 进程。第一个执行属性编辑、撤销、重做、导入、保存副本，再新建一个序列并关闭。第二个检查恢复内容和历史隔离。第三个加载临时数据库并选择项目，检查可以编辑且临时副本已清理。测试向真实控件发送 Avalonia 路由事件，覆盖新建、撤销、重做、菜单操作和文本框跨序列焦点，分别核对英文和中文窗口标题与菜单文字。系统文件对话框、物理键盘及输入法仍需单独验证。此窗口暂未接入监看和时间轴。

### M2 从指定数据库打开工作副本

启动页和文件菜单提供“打开数据库副本”（Ctrl+L）。Oak.Application 只用系统 libsqlite3（运行时依赖） 的在线备份接口读取源文件，按 256 页分批复制到私有临时目录。Quercus C ABI 负责验证副本、枚举项目和按 UUID 加载。编辑会话从完整快照重新构造，另存只写新 .ove。仅支持本地 SQLite 文件，未实现回写或替换默认库。

* Esc 可以取消后台复制或列表加载，单次原生调用返回后检查取消状态。quercus_storage_library_list_json 每次调用只枚举一次，超过 64 KiB 时扩容重取。读取项目和捕获快照在后台执行，在窗口线程构造独立编辑会话。
* SDK 测试保持 SQLite 读事务，写入中文项目到 WAL，再从备份打开并编辑，逐字节检查源主文件和 WAL。额外测试在复制途中取消、重试超过 64 KiB 的列表，并在 Linux 核对 quercus_storage_close_sqlite_copy 释放临时库的文件描述符。未对真实用户数据库做测试。
