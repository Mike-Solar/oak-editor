using System.Globalization;

internal static class Labels
{
    private static bool Chinese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    public static string AiEdits => Chinese ? "允许建议一次剪辑（需共享工程概览）" : "Suggest one edit (requires project overview)";
    public static string AiApply => Chinese ? "确认并执行" : "Apply this edit";
    public static string AiReject => Chinese ? "忽略建议" : "Dismiss";
    public static string AiStale => Chinese ? "工程或序列已变化，请重新提问。" : "The project or sequence changed. Ask again.";
    public static string AiCut => Chinese ? "切割片段，帧号" : "Split clip at frame";
    public static string AiAppend => Chinese ? "追加轨道" : "Append track";
    public static string AiPending => Chinese ? "待确认，尚未修改工程" : "Pending confirmation. No changes applied.";
    public static string Ai => Chinese ? "AI 助手" : "AI assistant";
    public static string Ask => Chinese ? "发送" : "Send";
    public static string AiCancel => Chinese ? "取消" : "Cancel";
    public static string AiPrompt => Chinese ? "询问剪辑建议…" : "Ask for editing advice…";
    public static string AiBusy => Chinese ? "等待回复…" : "Waiting for response…";
    public static string AiProject => Chinese ? "本次允许发送工程名、轨道与剪辑信息" : "Share project name, tracks and clips for this question";
    public static string AiMedia => Chinese ? "本次允许发送素材清单和完整路径" : "Share media list and full paths for this question";
    public static string AiConfig => Chinese ? "请配置 OAK_AI_API_KEY，并检查 OAK_AI_BASE_URL。" : "Configure OAK_AI_API_KEY and check OAK_AI_BASE_URL.";
    public static string AiFailed => Chinese ? "请求失败，请检查网络、模型和服务配置。" : "Request failed. Check the network, model and service settings.";
    public static string StopExtension => Chinese ? "回滚并停止扩展" : "Roll back and stop extension";
    public static string ExtensionEdit => Chinese ? "扩展请求编辑时间轴" : "Extension timeline edit";
    public static string SessionAllow => Chinese ? "本次会话允许" : "Allow for this session";
    public static string Deny => Chinese ? "拒绝" : "Deny";
    public static string ExtensionStopped => Chinese ? "扩展宿主已停止" : "Extension host stopped";
    public static string TimelineExport => Chinese ? "导出剪辑时间线（不含效果和字幕）" : "Export cuts (no effects or captions)";
    public static string ExchangeNotice => Chinese ? "仅交换基础剪辑。请另存 OVE 保留完整工程。" : "Basic cuts only. Save an OVE copy to keep the full project.";
    public static string ExchangeBusy => Chinese ? "正在交换时间线，按 Esc 取消" : "Transferring timelines · Esc to cancel";
    public static string VideoExport => Chinese ? "导出 MP4（H.264、AAC，烧录可见字幕）" : "Export MP4 (H.264, AAC, burn visible captions)";
    public static string CleanExport => Chinese ? "导出 MP4（H.264、AAC，不烧录字幕轨）" : "Export MP4 (H.264, AAC, omit caption tracks)";
    public static string ProResExport => Chinese ? "导出 MOV（ProRes 4:2:2、PCM，烧录可见字幕）" : "Export MOV (ProRes 4:2:2, PCM, burn visible captions)";
    public static string WaveExport => Chinese ? "导出 WAV（48 kHz 立体声）" : "Export WAV (48 kHz stereo)";
    public static string CancelExport => Chinese ? "取消导出" : "Cancel export";
    public static string Exported => Chinese ? "已导出" : "Exported";
    public static string ExportWaiting => Chinese ? "排队中" : "Queued";
    public static string ExportStopping => Chinese ? "正在取消" : "Cancelling";
    public static string ExportBusy => Chinese ? "正在导出，请等待完成或取消导出" : "Wait for the current export or cancel it";
    public static string Overlay => Chinese ? "画面交互" : "Viewer controls";
    public static string NoOverlay => Chinese ? "插件没有画面交互控件" : "No viewer controls for this effect";
    public static string OverlayHelp => Chinese ? "在序列查看器中操作，按 Esc 退出" : "Edit in the sequence viewer. Press Esc to exit";
    public static string CancelPlugin => Chinese ? "取消插件渲染" : "Cancel plugin render";
    public static string GenerateProxy => Chinese ? "生成代理" : "Generate proxy";
    public static string CancelProxy => Chinese ? "取消代理转码" : "Cancel proxy encoding";
    public static string EnableProxy => Chinese ? "启用代理" : "Enable proxy";
    public static string DisableProxy => Chinese ? "停用代理" : "Disable proxy";
    public static string ProxyReady => Chinese ? "代理已就绪" : "Proxy ready";
    public static string ProxyCancelled => Chinese ? "已取消代理转码" : "Proxy encoding cancelled";
    public static string EditParameters => Chinese ? "在检查器中编辑参数" : "Edit parameters in inspector";
    public static string SequenceTime => Chinese ? "序列时间（秒，分数）" : "Sequence time (fractional seconds)";
    public static string MediaTime => Chinese ? "素材时间（秒，分数）" : "Media time (fractional seconds)";
    public static string SetKey => Chinese ? "写入关键帧" : "Set keyframe";
    public static string DeleteKey => Chinese ? "删除关键帧" : "Remove keyframe";
    public static string[] Curves => Chinese ? ["保持", "线性", "贝塞尔"] : ["Hold", "Linear", "Bezier"];
    public static string OffStack => Chinese ? "主效果栈外的节点" : "Nodes outside the main stack";
    public static string VideoEffects => Chinese ? "视频效果" : "Video effects";
    public static string UpdateGain => Chinese ? "请更新 Quercus 以编辑片段增益。" : "Update Quercus to edit clip gain.";
    public static string Sidechain => Chinese ? "侧链触发轨道" : "Sidechain source";
    public static string Accumulator => Chinese ? "此前已混合的音轨" : "Previously mixed tracks";
    public static string MissingSidechain => Chinese ? "轨道已丢失" : "Missing track";
    public static string ClipMix => Chinese ? "片段音频" : "Clip audio";
    public static string ClipGain => Chinese ? "片段增益（倍数）" : "Clip gain (×)";
    public static string ClipPan => Chinese ? "片段声像" : "Clip pan";
    public static string FadeIn => Chinese ? "淡入（秒）" : "Fade in (seconds)";
    public static string FadeOut => Chinese ? "淡出（秒）" : "Fade out (seconds)";
    public static string ApplyFades => Chinese ? "应用淡入淡出" : "Apply fades";
    public static string AudioEffects => Chinese ? "音频效果" : "Audio effects";
    public static string AudioName(string id)
    {
        string name = id.Split('.').Last();
        return name switch
        {
            "volume" or "volume_in" => Chinese ? "音量" : "Volume",
            "pan" or "panning_in" => Chinese ? "声像" : "Pan",
            "eq" => Chinese ? "均衡器" : "EQ",
            "compressor" => Chinese ? "压缩器" : "Compressor",
            "limiter" => Chinese ? "限幅器" : "Limiter",
            "gate" => Chinese ? "噪声门" : "Gate",
            "ducking" => Chinese ? "自动闪避" : "Ducking",
            "low_gain_db" => Chinese ? "低频增益 (dB)" : "Low (dB)",
            "mid_gain_db" => Chinese ? "中频增益 (dB)" : "Mid (dB)",
            "high_gain_db" => Chinese ? "高频增益 (dB)" : "High (dB)",
            "attack_ms" => Chinese ? "启动 (ms)" : "Attack (ms)",
            "release_ms" => Chinese ? "释放 (ms)" : "Release (ms)",
            "hold_ms" => Chinese ? "保持 (ms)" : "Hold (ms)",
            "threshold_db" => Chinese ? "阈值 (dB)" : "Threshold (dB)",
            "ratio" => Chinese ? "压缩比" : "Ratio",
            "amount_db" => Chinese ? "衰减 (dB)" : "Amount (dB)",
            "makeup_db" => Chinese ? "补偿增益 (dB)" : "Makeup (dB)",
            "ceiling_db" => Chinese ? "上限 (dB)" : "Ceiling (dB)",
            _ => id
        };
    }
    public static string Effects => Chinese ? "效果库" : "Effects";
    public static string Nodes => Chinese ? "节点编辑器" : "Node editor";
    public static string ChooseClip => Chinese ? "请在时间轴选择视频或音频片段" : "Select a video or audio clip in the timeline";
    public static string AddEffect => Chinese ? "添加效果" : "Add effect";
    public static string Earlier => Chinese ? "上移效果" : "Move effect up";
    public static string Later => Chinese ? "下移效果" : "Move effect down";
    public static string Bypass => Chinese ? "旁路效果" : "Bypass effect";
    public static string Activate => Chinese ? "启用效果" : "Enable effect";
    public static string DeleteEffect => Chinese ? "删除效果" : "Remove effect";
    public static string Disconnect => Chinese ? "断开连线，保留节点" : "Disconnect and keep nodes";
    public static string OutputPort => Chinese ? "选择输出端口" : "Select output port";
    public static string InputPort => Chinese ? "连接到此输入" : "Connect to input";
    public static string Dissolve => Chinese ? "溶解" : "Dissolve";
    public static string KeyMix => Chinese ? "遮罩混合" : "Key Mix";
    public static string DisconnectFirst => Chinese ? "请先断开所有连线" : "Disconnect all ports first";
    public static string ConnectHint => Chinese ? "先点输出，再点目标输入。点击连线上的 × 可断开。" : "Select an output then an input. Click × on a wire to disconnect.";
    public static string Captions => Chinese ? "字幕" : "Captions";
    public static string ImportCaptions => Chinese ? "导入字幕" : "Import subtitles";
    public static string ExportCaptions => Chinese ? "导出此轨字幕" : "Export subtitle track";
    public static string SubtitleExport => Chinese ? "另存为新的 SRT、VTT 或 ASS 文件" : "Save to a new SRT, VTT or ASS file";
    public static string AddCaptionTrack => Chinese ? "新建字幕轨" : "Add caption track";
    public static string StartFrame => Chinese ? "起始帧" : "Start frame";
    public static string FrameCount => Chinese ? "持续帧数" : "Frames";
    public static string UsePlayhead => Chinese ? "从播放头开始" : "Start at playhead";
    public static string Show => Chinese ? "显示" : "Show";
    public static string Hide => Chinese ? "隐藏" : "Hide";
    public static string Lock => Chinese ? "锁定" : "Lock";
    public static string Unlock => Chinese ? "解锁" : "Unlock";
    public static string PendingLayout => Chinese ? "请先应用字幕位置或放弃修改" : "Apply or discard caption positioning first";
    public static string PendingCue => Chinese ? "请先更新字幕或放弃修改" : "Update or discard the caption draft first";
    public static string DetachStyle => Chinese ? "解除样式关联" : "Detach style";
    public static string CaptionStyle => Chinese ? "字幕样式" : "Caption style";
    public static string Inherit => Chinese ? "使用轨道样式" : "Use track style";
    public static string[] StyleFields => Chinese ?
        ["字体", "字号（画高比例）", "字重", "斜体", "下划线", "文字 RRGGBBAA", "背景 RRGGBBAA", "描边", "描边 RRGGBBAA", "发光", "动画", "单位", "持续帧数", "反向"] :
        ["Font", "Size (frame fraction)", "Weight", "Italic", "Underline", "Text RRGGBBAA", "Fill RRGGBBAA", "Stroke", "Stroke RRGGBBAA", "Glow", "Motion", "Unit", "Duration (frames)", "Reverse"];
    public static string[] Motions => Chinese ? ["静止", "淡入", "滑入", "逐步显示", "高亮"] : ["Still", "Fade", "Slide", "Reveal", "Highlight"];
    public static string[] Units => Chinese ? ["逐字", "逐词", "逐行"] : ["Character", "Word", "Line"];
    public static string UpdateCaption => Chinese ? "更新字幕" : "Update caption";
    public static string DeleteCaption => Chinese ? "删除字幕" : "Delete caption";
    public static string InsertCaption => Chinese ? "插入字幕" : "Insert caption";
    public static string[] Alignment => Chinese ? ["左对齐", "居中", "右对齐"] : ["Left", "Center", "Right"];
    public static string LayoutDetails => Chinese ? "精确位置（画面比例）" : "Position (frame fractions)";
    public static string[] LayoutFields => Chinese ? ["水平偏移", "垂直偏移", "宽度", "水平边距", "垂直边距"] :
        ["X offset", "Y offset", "Width", "X margin", "Y margin"];
    public static string Anchor => Chinese ? "字幕位置" : "Caption position";
    public static string ApplyPosition => Chinese ? "应用位置" : "Apply position";
    public static string InvalidCaption => Chinese ? "请填写字幕、非负起始帧和正的持续帧数" :
        "Enter text, a nonnegative start frame and a positive duration";
    public static string[] Anchors => Chinese ? ["左上", "上中", "右上", "左中", "中心", "右中", "左下", "下中", "右下"] :
        ["Top left", "Top center", "Top right", "Middle left", "Center", "Middle right", "Bottom left", "Bottom center", "Bottom right"];
    public static string AddTextClip => Chinese ? "添加文字片段" : "Add text clip";
    public static string EditTextClip => Chinese ? "编辑文字片段" : "Edit text clip";
    public static string InvalidTitle => Chinese ? "请填写文字和有效的帧范围" : "Enter text and a valid frame range";
    public static string NewVideo => Chinese ? "新建视频轨" : "Add video track";
    public static string NewAudio => Chinese ? "新建音频轨" : "Add audio track";
    public static string Target => Chinese ? "选择切割目标轨 (Ctrl+K)" : "Target track for split (Ctrl+K)";
    public static string VideoOutput => Chinese ? "显示视频轨" : "Video output";
    public static string Mute => Chinese ? "静音" : "Mute";
    public static string Solo => Chinese ? "独听" : "Solo";
    public static string Snap => Chinese ? "吸附" : "Snap";
    public static string SnapHint => Chinese ? "移动时吸附到播放头和剪辑边界" : "Snap to playhead and clip edges";
    public static string Occupied => Chinese ? "目标位置已有片段" : "Destination occupied";
    public static string PreviewSignal => Chinese ? "提交给合成器的预览信号，显示器输出取决于系统设置" :
        "Preview signal sent to the compositor. Monitor output depends on system settings.";
    public static string TrimHint => Chinese ? "拖动两端修剪联动片段，按 Delete 删除选中片段及其关联片段并保留空隙" : "Drag an edge to trim linked clips. Delete lifts selected and linked clips, leaving a gap.";
    public static string CannotTrim => Chinese ? "无法修剪，请检查锁定、速度和联动边界" :
        "Cannot trim. Check track locks, speed and linked edges";
    public static string CannotMove => Chinese ? "请检查轨道锁定和片段的帧边界" : "Check track locks and clip frame boundaries";
    public static string Split => Chinese ? "切割目标轨" : "Split targeted tracks";
    public static string NothingToSplit => Chinese ? "请选择播放头下有片段的未锁定音视频轨" :
        "Target an unlocked video or audio clip spanning the playhead";
    public static string ZoomOut => Chinese ? "缩小时间线" : "Zoom out timeline";
    public static string ZoomIn => Chinese ? "放大时间线" : "Zoom in timeline";
    public static string Cameras => Chinese ? "多机位" : "Multicam";
    public static string Angle => Chinese ? "选作机位" : "Use as angle";
    public static string CreateCameras => Chinese ? "新建多机位" : "Create multicam";
    public static string CutAngle => Chinese ? "切换时切割" : "Cut on switch";
    public static string CameraHint => Chinese ? "在项目页勾选至少两段视频，在空序列中创建多机位。" :
        "Select at least two videos in Project and create a multicam clip on an empty sequence.";
    public static string Project => Chinese ? "项目" : "Project";
    public static string Tracks => Chinese ? "时间线" : "Timeline";
    public static string FileMenu => Chinese ? "文件" : "File";
    public static string EditMenu => Chinese ? "编辑" : "Edit";
    public static string Close => Chinese ? "关闭窗口" : "Close window";
    public static string NoData => Chinese ? "无法确定应用数据目录" : "Application data folder unavailable";
    public static string SequenceName => Chinese ? "序列 1" : "Sequence 1";
    public static string Interlaced => Chinese ? "隔行扫描" : "Interlaced";
    public static string WindowTitle => Chinese ? "Oak   /   工程" : "Oak   /   Project";
    public static string Undo => Chinese ? "撤销" : "Undo";
    public static string Redo => Chinese ? "重做" : "Redo";
    public static string Apply => Chinese ? "应用属性" : "Apply properties";
    public static string NewProject => Chinese ? "新建工程" : "New project";
    public static string Open => Chinese ? "打开 OVE / OTIO / FCPXML 副本" : "Open OVE / OTIO / FCPXML copy";
    public static string Recover => Chinese ? "恢复工程" : "Recover project";
    public static string AutoSave => Chinese ? "已自动备份" : "Backed up";
    public static string Import => Chinese ? "导入素材" : "Import media";
    public static string SaveCopy => Chinese ? "另存副本" : "Save a copy";
    public static string Properties => Chinese ? "序列属性" : "Sequence properties";
    public static string Name => Chinese ? "名称" : "Name";
    public static string Width => Chinese ? "宽度" : "Width";
    public static string Height => Chinese ? "高度" : "Height";
    public static string Numerator => Chinese ? "帧率分子" : "FPS numerator";
    public static string Denominator => Chinese ? "帧率分母" : "FPS denominator";
    public static string Create => Chinese ? "新建序列" : "New sequence";
    public static string Discard => Chinese ? "放弃输入" : "Discard input";
    public static string WorkingCopy => Chinese ? "工作副本   ·   原工程保持不变" : "Working copy   ·   Original unchanged";
    public static string Editing => Chinese ? "编辑序列" : "Editing";
    public static string History => Chinese ? "历史" : "History";
    public static string Pending => Chinese ? "请先应用属性、新建序列或放弃输入" : "Apply the properties, create a sequence or discard your input first";
    public static string Changed => Chinese ? "更改已应用" : "Changes applied";
    public static string ChooseNew => Chinese ? "另存副本（请选择新文件）" : "Save a copy to a new file";
    public static string LocalOnly => Chinese ? "需要本地路径" : "Choose a local path";
    public static string Imported => Chinese ? "已导入" : "Imported";
    public static string Saved => Chinese ? "已另存" : "Saved copy";
    public static string Library => Chinese ? "打开数据库副本" : "Open library copy";
    public static string Opening => Chinese ? "正在打开项目，按 Esc 取消" : "Opening project, Esc to cancel";
    public static string Reading => Chinese ? "正在复制项目库，按 Esc 取消" : "Copying library, Esc to cancel";
    public static string Empty => Chinese ? "项目库为空" : "Empty library";
    public static string Cancelled => Chinese ? "已取消" : "Cancelled";
    public static string Source => Chinese ? "素材查看器" : "Source";
    public static string Timeline => Chinese ? "序列查看器" : "Sequence";
    public static string OutputPeaks => Chinese ? "输出峰值 · 左 / 右 (dBFS)" : "Output peaks · L / R (dBFS)";
    public static string First => Chinese ? "首帧" : "First frame";
    public static string Last => Chinese ? "末帧" : "Last frame";
    public static string CurrentTime => Chinese ? "当前时间码" : "Current timecode";
    public static string Duration => Chinese ? "总时长" : "Duration";
    public static string Previous => Chinese ? "上一帧" : "Previous frame";
    public static string Next => Chinese ? "下一帧" : "Next frame";
    public static string Append => Chinese ? "追加视频到 V1" : "Append video to V1";
    public static string Select => Chinese ? "请先选择序列" : "Select a sequence first";
    public static string AppendLinked => Chinese ? "追加到 V1 / A1" : "Append to V1 / A1";
    public static string AppendAudio => Chinese ? "追加音频到 A1" : "Append audio to A1";
    public static string Scopes => Chinese ? "示波器" : "Scopes";
    public static string[] Views => Chinese ? ["画面", "直方图", "波形图", "矢量图"] :
        ["Picture", "Histogram", "Waveform", "Vectorscope"];
    public static string Play => Chinese ? "播放" : "Play";
    public static string Pause => Chinese ? "暂停" : "Pause";
}
