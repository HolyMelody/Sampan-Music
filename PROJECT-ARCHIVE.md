# Sampan Music Original：核心交接档案

更新：2026-12-16（Asia/Shanghai）。权威文件 E:/My_New/Music-Original/PROJECT-ARCHIVE.md。当前只归档整理；产品开发、编译、测试、GUI、播放均停止。原始长摘要压缩留在 evidence/archive-before-core-closeout.json.gz，以下保留可影响接手决定的核心内容。

## 真实愿景与优先级

Windows 桌面音乐播放器，声音清晰干净、切歌不中断、同专辑听感音量一致，当前实际输出格式清楚可见且有证据。尽可能降低CPU/内存，保留既有UI版式并使操作简洁清楚；程序化音效应让普通人也能轻松调音。功能数量不能替代听感、可靠性和真实设备验收。

原任务顺序：A 常速speed=1旁路无用tempo DSP并保证EQ/seek/pause/切速率拓扑；B 下一首预载、专辑内gapless、跨专辑边界保留；C 后台低优先级ReplayGain/EBU R128扫描和平滑归一；D ASIO/原生DSD最后可选评估。未运行标NOT RUN。任务书原文已保存 evidence/original-historical-files/飞舟-音质任务书.md，14187 bytes，SHA256 0963729596d3f093b2b0ee102e1796c3a8ec035811389e63a5f31026409e4e50。

## 产品线、代码和分支

Original与Sound Studio各自独立；不得把Studio快照、离线harness通过或EXE发布当成原版当前同版本验收。Light/Pro与Skill/desktop-tree全部排除。

- Original可核准历史基线：7de9c73b045e028d026ad98f457e95f6a64f588a。完整源码快照 evidence/repository/original-7de9c73.zip；完整提交历史 evidence/repository/original-history.bundle，经git bundle verify成功；可恢复裸库 evidence/repository/original-history.git，refs/heads/original-baseline。文件大小与SHA256在 evidence/repository/manifest.json。
- 共享源 D:/Melody/untamed 当前是 feature/sound-studio-ai-dj，HEAD 5aa6eb9a96c079c830874821cda3d2b240a64a29；本地main也指向该提交。它不是干净的Original工作树。原版历史与Studio后续改动未在本轮合并。
- 18个dirty路径完整原路径、逐字节副本与SHA256在 evidence/shared-checkout-dirty/manifest.json；18文件合计376152 bytes，源未修改。涉及README、Docs/README-en.md、Docs/continuation-verification.md及15个Views页面。
- D:/Melody/untamed/.git被多个Studio worktree共用。迁移/删除common Git会破坏其他工作树，当前保留，需Studio迁移owner统一处理。
- E:/My_New/Music-Original 是独立归档Git仓库，分支 archive/music-original-20261216，只跟踪本Markdown。gitee=xyh0817/Sampan-Music，github=HolyMelody/Sampan-Music；没有origin。最终提交和双远端结果见 evidence/git-closeout-latest.json，以本目录git HEAD为准。

## 核心历史：有效结果、失败与未验范围

02来源 01a272ed-d570-7c71-ab7e-55c433ef809d（2026-12-14）：20 turns/743 items已读完。关键turn 01a272f4-8560-7b92-b9fa-dee5b63bdcdd。常速tempo bypass、mixer预载/gapless、响度归一、EQ前级/headroom、缓存/离线/收藏/歌单；实现提交 b035b7a45d6ef6ff4314c992462fd719449660eb、4dd44d23532eacbc8991d7f3db34834d4c64489d。父提交实查为d435f2097e1f173da25866b573c95953122875b7；helper转录75d7为笔误。历史缓存先21项后27项通过、歌词11项通过；生命周期harness含20次取消循环，队列关闭压力200轮/8793任务。均为历史报告，未在本轮复验。

关键听感风险仍未闭环：封面/歌词误配；独占切换从头播或不能恢复；退出扬声器哒哒声；2026-12-14 17:34:25最后日志是切独占，无WER/dump，不得定因。gapless旧53ms静音、边界-109ms/-29ms与后续局部0ms并存，采集有不连续标记；exclusive 58-byte/0采样录音不可测，scheduledPcmGapMs=0不是物理无缝证据。响度扫描早期CPU+0.396个百分点超+0.3门槛，后续严格30秒另报告+0.193个百分点/+16MB，测量不可混为一次。

03来源 01a274a2-b2c0-77f3-b2a0-475fe5458ad8（2026-12-14）：9 turns/274 items完整覆盖。关键turn 01a274d6-375a-7833-958f-2990a4f9dbfa、01a27508-bf02-7b61-8a4e-450045fc3162、01a27512-ae17-7bc0-8e89-fc43b12762fa。提交0ffd85a/a5f20cd/7de9c73；cache27/27、lyrics11/11、Release0 errors/8 warnings。MSIX包SHA256 9007CEDCEB6EFCAA96F26481DCEBF3014AF389E9ABA016D1B402986CE7AD4FAC；包NotSigned且未安装/升级旧应用，不能等同新版可启动。历史桌面快捷方式仍指旧缺失exe；独立exe依赖与入口修复当时未验。用户撤回搜索排序/结果数改动，要求既有布局。

保留的失败：v145工具集缺失后改v143；DLL锁LNK1104；post-build斜杠路径MSB3073；缓存fixture缺JsonElement；错误AppPackages目录令publish exit1后重试成功；GitHub首次SSL_ERROR_SYSCALL后成功。ImageSharp 2.1.9及AOT/trim告警当时未修。后续某次通过不消除旧失败的证据价值。日志、exit文件、脚本/录音按下方路径保留。

A28来源 01a27a52-0b03-7033-9a05-d5127417dc77，turn01a27a52-4776-7262-b3ba-cc44a083760a（2026-12-15）：在integration commit949e4cfdfd339c421308f110818dcfa35459e2c2静态审查共用播放器设备/EQ恢复链。未找到默认设备/拔出/采样率变化恢复通知；确认的是独占设置变更经FreeStreams/BaeLoadSong/BaePlay尝试重建。EQ值保留不保证FX恢复；16kHz段在≤32kHz采样率跳过，托管默认48kHz预检可能与实际输出不同。无build/test/GUI/播放，不代表Original main当前能力。

A41来源 01a27a65-b873-7230-a5f1-76a207279aff，turn01a27a65-b9cd-7190-a499-9f0a3b3d5c95：原先helper误归Original-only，已依据实际949e4cf Studio集成基线修正；完整线程封送/AI Apply静态结论归Studio档，Original只保留关联。Studio协调者确认50088字节版档案已收录结论，并核验Original原始gzip148566 bytes，解压686275 bytes，SHA256 e64fd1e2604f9676ae465b393a90a93f3081e631e1986de841c6a3da7159b9a9；Studio副本复制回执仍待其writer。

W06（2026-12-16）有publish exit0、SampanMusic.exe718848 bytes，SHA256 DA921271E26FE822BDDA3557F3FB2B90A4917596486B3F064A109753F1C1A890；DLL SHA256 D8BA1C3E07FE7682C7E99CCA97A79A7BE3BB2BB80045CD0122FBF34B932E6E5E。位置 D:/Melody/coordination/music-validation/MUSIC-APP-PUBLISH-W06/publish/。Global后来以Original W06传递此发布记录，但这些事实不能证明Studio改动已合回原版或同版本声音验收。PID7924窗体/模块匹配已有回执，本轮仅只读查询其路径，未启动、停止或交互；声音播放及Studio行为NOT RUN。W01-W06证据仍在D:/Melody/coordination，未擅自迁移归属不清的共享目录。

## 可复用文件与论文/技术依据索引

- 两份历史完整运行目录分别保留 deliverables/SampanMusic（409文件373321708 bytes）与deliverables/SampanMusic-7de9c73（409文件389665260 bytes）。EXE哈希分别28d51c8cccf429f089a25c904f6279a85e92481d6a8ee83352540b61f50b0d99、59e7c50dc777bf763f12a81954560c9cf0936a007fda2cfd48938ef6f005abf7；彼此不是完全重复。只复制/校验，没有本轮启动验收。
- evidence/audio-regression：222文件68831092 bytes；evidence/audio-loudness-verification：76文件37206778 bytes；evidence/cache-regression：52文件2342529 bytes；evidence/audio-a-eq-harness：9文件122045 bytes。包含历史构建/失败日志、录音和依赖，未筛掉bin/obj/target。
- 上述6目录1177文件、871489412 bytes全部源/目标SHA256匹配。详尽来源路径/目标路径/逐文件hash：evidence/migration-manifests/SUMMARY.json及各单目录JSON。
- evidence/original-historical-files：20文件468981 bytes，包含四份飞舟任务/交接/交付文档、audio-managed/native/build失败日志、loudness-measured.csv和0521回归/publish日志；manifest.json含全路径与hash。
- evidence/bass-reference/含本地BASS API资料及manifest.json。未在02/03来源发现明确学术论文引用；主要依据是用户任务书、BASS_Mixer_StreamAddChannelEx/BASS_Mixer_StreamCreate/ChannelSetSync/bassmix-sync本地资料和回归报告，不能补造论文。D:/Melody/reference-Melody是独立第三方参考仓库；_source-research/sound-studio-20261215归Studio，不混入。
- 原始对话完整JSONL压缩记录在 evidence/conversations/；snapshots-index.json列原始/压缩字节与raw SHA256。历史长摘要原件压缩至 evidence/archive-before-core-closeout.json.gz。Rust/Cargo独有信息若后续发现必须保留；本轮没有将C#/C++项目误称Rust或删除编译缓存。

## 已删旧对话与待交接来源

以下9条均实际获得delete_thread deleted:true，在摘要覆盖和原始快照核验后删除；不是not-found计数：
- 01a274a2-b2c0-77f3-b2a0-475fe5458ad8
- 01a272ed-d570-7c71-ab7e-55c433ef809d
- 01a27a52-0b03-7033-9a05-d5127417dc77
- 01a27a65-b873-7230-a5f1-76a207279aff
- 01a27cd4-f1e3-79f2-8f32-3ff8778bb009
- 01a27cd4-e437-76c1-8283-30a72d77c60f
- 01a27cc8-a17f-7ac0-89b1-29b8c49e136b
- 01a27cc3-c83d-7d93-87a1-627d56d270e5
- 01a27cd5-09bc-7f91-bcfd-86e6cbcee0d5

回执索引 evidence/conversations/deletion-receipts.json；A28/A41与helper02/03另有单批工具原始回执JSON。helper02/03分别最终归纳turn01a27cef-05b7-7423-899d-78242c09d594、01a27cef-0176-73e1-a3c1-e755502510f7，归档工具上游暂时不可用/游标错误不作为产品失败。

仍保留：愿景/当前执行01a27c88-9a0f-7e60-9500-ad4d36e72d48；A37混合01a27a62-811b-7dc1-ba97-c6ab488d4df6已覆盖Original部分，Studio计划/资源停止事实由Studio归档，指定Studio唯一writer为删除owner，本侧不重复删除；混合04 01a2752a-5d37-7100-bc40-2b1e887fb345的Original摘要已收录，其后Studio完整分页仍由Studio helper收尾。Original原始任务书旧thread01a2709b-41ea-7101-baa7-8c237709d00f未找到，未计删除，任务书文件已独立保存。其余Studio/跨产品来源移交各owner，未扩大本侧删除范围。

混合04 Original历史段turn01a2752c-4120-7a62-bc1d-a148b1d98784：main7de9c73、0.5.21，报告DSP72/72/cache27/27/lyrics11/11、Release0错误90警告及窗口/预设交互；非实体音频/蓝牙验收。后续5aa6eb9/0.5.29/PID24976属于Studio，不用于本版验收。

## 清理结果、阻塞与接手入口

实际搜索已覆盖D:/Melody、D:/Wu、E:/tmp-work顶层及Music候选目录；D:/Wu/Sampan系列属于搜索产品，不处理；E:/tmp-work/feizhou为空且归属不足，不删除；D:/Melody/Music内歌曲/歌词属于用户数据，未改动。Skill完全排除。

最终按用户新增明确授权，仅清理两份已逐文件复核SHA256的纯交付副本：D:/Melody/SampanMusic，409文件373321708 bytes；D:/Melody/SampanMusic-7de9c73，409文件389665260 bytes。实际删除818文件、762986968 bytes，两个源目录均已不存在；E盘完整副本保留。清理回执 evidence/cleanup-final-deliverables-receipt.json。早期六目录整批Remove-Item调用在执行前被审批拒绝，原始原因仅为blocked by policy；本次缩限到两份不含Git/编译缓存且无进程使用的交付目录后执行成功。其余四目录audio-regression、audio-loudness-verification、cache-regression、audio-a-eq-harness仍属于旧拒绝项，保持受阻；含源码、编译缓存或历史证据，359文件108502444 bytes保留源处；根目录15份历史log/csv已逐文件复核E盘副本SHA256后删除414245 bytes，路径/回执见 evidence/cleanup-root-log-duplicates-receipt.json；全部20份历史文件在E盘保留，剩余5份任务/交接Markdown共54736 bytes仍保留源处。累计实际文件删除833个、763401213 bytes。

旧SampanMusic-Archive.md（9796 bytes）含Studio A17许可细目，等待Studio覆盖/接收后再处理，不把它当第二份权威档。共享Git、W06运行目录和Studio工作树均未迁移/删除；这些是明确残留，不声称唯一文件夹归并已全部完成。

下一位AI从本Markdown、manifest和git bundle恢复；先收取Studio对A41副本/A37删除/混合04覆盖回执，再按产品线协作处理仍保留的源码/编译缓存及共享Git迁移。产品侧仍缺独占物理gapless、设备切换/蓝牙、实曲听感、弱网恢复、完整UI与当前输出格式的同版本真实验收。重复调度与资源窗口细节已压缩到旧摘要证据，不再逐条扩写。完成收口后本愿景线程等待用户或下一位AI指令。

任务书整理helper01a27cd5-09bc-7f91-bcfd-86e6cbcee0d5，turn01a27cd5-0f72-7383-acb6-0c4b5a6af464：原来源未找到，helper因上游服务断开失败，无新增产品结果；原任务书文件已保留。完整可用helper快照及hash见snapshots-index.json。

A10归属已核准为Studio：来源01a27a3a-e101-7a60-bc33-eb175ec49abe，helper01a27cd4-0179-7e31-b643-6a204a668154；完整helper快照 evidence/conversations/helper-a10-routing.json.gz已转交Studio愿景/唯一writer，覆盖与删除由该owner负责，Original不计删除。
