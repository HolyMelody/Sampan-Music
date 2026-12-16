# Sampan Music 声音工作室｜核心交接

## 最初愿景与边界

普通用户容易理解，进阶用户可控：声音干净、切歌平顺、同专辑音量一致，真实输出格式可见可证；EQ/DSP参数、预设、说明和实际音频链一致。保留既有UI版式，重视听感、实测、稳定、低空闲开销和回滚。A：1.0x绕过不必要tempo DSP；B：预载下一首和同专辑无缝、失败静默回退；C：默认关闭的可续/可取消响度扫描及平滑ReplayGain；D：ASIO/DSD后续评估。AI只接受白名单数值/命名操作，严格校验→预览→用户确认→应用，可撤销；取消/错误无副作用，默认不导出凭据、个人路径或历史，回调不做网络/磁盘/阻塞。

仅代表Studio独立线，尚未合回Music Original；Light、Pro、Skill/desktop-tree全部排除。A28归Original；A41实际审查Studio integration，Original只保留关联指针；A37和混合04跨线分别归档，单一owner删除。

## 代码、分支与保留材料

- 当前归档工作树 `E:/My_New/Music-Studio`，分支 `archive/sound-studio`，基于 `949e4cfdfd339c421308f110818dcfa35459e2c2`。`.git`仍指向共享 `D:/Melody/untamed/.git/worktrees/Music-Studio`，尚非独立仓库。不得删除共享Git。
- 历史integration：`C:/Users/xyh/.codex/worktrees/sound-studio-integration/untamed`，949e4cf，审查时clean/ahead github/main 28；candidate同基线但有17项dirty。`D:/Melody/untamed`为feature/sound-studio-ai-dj，HEAD `5aa6eb9a96c079c830874821cda3d2b240a64a29`且有用户dirty。这些树/产物不能混称。
- A9 ancestry审查：A1独有 `5e73bf9`→`ee4d699`→`44ed9f6`未在当时integration祖先链；A2/A3按patch比较已包含，不代表功能验证。后续交接曾称A1已整合，版本差异必须重核。当前收口不合并产品代码。
- `preserved-source-deltas/candidate-949e4cf/`和`feature-sound-studio-ai-dj/`保存dirty.patch、status、source元数据；候选还保留UndoUiContractFixture.cs。补丁不等同完整工作区/分支历史。未发现独立Git bundle。

## 可复用产物与真实验证范围

历史记录：persistence 9/9（失败回滚/重试），UI contract build/run成功（静态/mock，非WinUI）；native DSP harness 109项通过（无设备）；W02 v143/MSVC14.44 native Release x64 exit0，PE32+ x64，31/31托管入口匹配32个exports；DLL SHA256 `D8BA1C3E07FE7682C7E99CCA97A79A7BE3BB2BB80045CD0122FBF34B932E6E5E`。W06 interop13/13，Process.Modules确认加载路径及hash。证据原路径：`D:/Melody/coordination/music-validation/MUSIC-NATIVE-20261216-0210/`、`MUSIC-INTEROP-W06/evidence/`；W01/W03/W04/W05失败证据保留。

Original W06只记publish exit0、EXE SHA256 `DA921271E26FE822BDDA3557F3FB2B90A4917596486B3F064A109753F1C1A890`及进程窗体/DLL加载事实。PID7924归属未知，没有交互、播放或Studio行为验收；不可当Studio最终Demo。LOCALAPPDATA环境覆盖未改变.NET实际用户目录，打开文件会替换队列自动播放，因此未做合成WAV播放。

失败链：native首次launcher路径错未运行；MSBuild空格拆分MSB1008未编译；W03/W04 interop门禁失败；W05 NuGet path1 restore错误，五个子进程路径变量后W06才成功。app publish另曾缺快速上手文档MSB3030、XAML MarkupCompilePass2/LocalAssembly失败；CS0136隔离补丁不等于最终产物。每轮证据按版本区分。

## 关键问题、有效结论与限制

下述A7–A43均限949e4cf集成快照，基本为只读静态审查，未运行build/test/publish/GUI/playback；不将搜索到的旧测试文本当本轮结果。

- **真实DSP与平滑（A7/A17/A23/A27/A29）**：legacy EQ更新先拆后建FX并重建混响；无系数插值/交叉淡变，旧滤波历史不保留，有未实听的瞬态风险。callback不取控制mutex，拆FX先于停WASAPI，预载与shutdown交错安全性未证实。legacy void API安装可部分失败且不回滚/反馈；独立parametric API有候选回滚和运行门禁，但不是普通设置路径。EQ范围±12dB、preamp −24…0、最多10 filters，Q0.25…10、slope0.1…1；UI/AI固定十段，不提供逐filter控制。managed/native采样率来源不同，Nyquist校验可能不同；旧API钳位与参数化拒绝策略不同。A27的18.5/120/144/240dB仅条件参数包络，不是实测跳变。
- **界面/预设（A8/A11/A12/A13/A18/A24/A31）**：设置→声音工作室可达，播放栏入口依赖有歌曲。曲线仅十段增益折线，不是真实频响。用户预设仅保存十段，不含开关/前级/响度/混响/速度音高；风格预设不自动启用EQ，无法保证人声/乐器识别等文案。有效前级是headroom规则计算，非峰值测量、非保证无削波。刷新FIFO执行时读取最新Settings，最终UI选择收敛；bands/index分别持久化而非原子。撤销EQ恢复打开时快照；同音量A/B未验证可用。
- **AI安全/导入导出（A15/A16/A19/A20/A21/A36/A40）**：PasswordVault后端、key不入普通Settings；string未清零，未见删除key UI。超时和用户取消同映射CancelledNoPreview；坏HTTP/JSON/schema分层报错但坏状态/超时测试缺口。explanation纯TextBlock，未见Markdown/XAML/链接激活；Unicode双向格式字符未全过滤。singleton初始化在MainWindow激活后异步捕获失败；DI构造异常理论风险未实测。导出不含key/路径，剪贴板失败可手动复制，无文件回退，导出失败旧文本未清。TextBox无粘贴前大小限制；codec64KiB UTF8、深度8，events1–64/bands10等后验校验；同步解析可能占UI。schema必须1，appVersion只检查格式不比高低；跨版本测试不足。
- **状态与能力（A25/A26/A33/A39/A42）**：响度默认关、−18LUFS，仅有效本地扫描缓存生效并受峰值约束；Tempo25–200%默认100%，Pitch UI±6/native±12，Reverb0–60%默认0；未发现独立crossfeed/bass boost/Echo处理。实时频谱完整链未查完，能力未证实，不能断言不存在。重置保留EQ/响度开关，但_lastTempo/Pitch/Reverb缓存未清，可能恢复旧值；bypass期间异常退出可留下持久化EQ关闭；MSIX“重置软件”未显式清WinRT LocalSettings。
- **线程封送（A41）**：专用播放线程；普通EQ/混响/响度入队；AI Apply经UI dispatcher→异步等playback native→回UI提交；未见Wait/Result或仓库UI直接native。公开同步SetParametricEqualizer可能被外部调用绕过；未测thread ID、耗时/等待上界。
- **发布与布局/许可（A17许可/A34/A35/A38）**：自包含win-x64只是发布意图；完整BASS依赖、bassloud、Assets/appsettings、PRI和资源解析未动态核验；LocalAppData需可写。窄窗约292/272px裁切是XAML推导非实机。BASS DLL/.lib、VC runtime专属许可/NOTICE/来源与最终包映射未确认；NuGet传递依赖/SBOM/随包许可未核验，根AGPL不能替代第三方条款。
- **夹具与中止（A37/A43）**：配置/UI-contract用fake；persistence落随机TEMP并保留目录，不代表触碰真实用户设置。A37计划不是执行结果；2026-12-16 00:06:03北京CPU100%触发停止，首条persistence restore未运行。A14/A22/A30/A32因429失败，没有最终完整矩阵/调用图；已有局部证据不能补称完成。

## 下一位AI的剩余事项

优先保护共享Git、dirty与独有提交，建立完整可验证迁移manifest及独立Git备份；按hash核对完整可运行产物/失败日志和论文，再删纯重复备份。混合04 `01a2752a-5d37-7100-bc40-2b1e887fb345` 的Studio完整分页尚未完成，保留来源。真实应用启动/隔离GUI/基础播放与最终听感仍待单独授权；本轮没有产品开发/构建/播放。D:/Wu深层与E:/tmp-work盘点未完成。

论文/依据：本批静态审查未引用可核实学术论文；用户任务书/交接原路径 `D:/Melody/飞舟-音质任务书.md`、`飞舟-当前进度与下一AI交接.md`、`飞舟-音质改造-交付.md`、`D:/Wu/codex提示词/SampanMusic_音频链路与播放稳定性_续作提示词.md`；项目Docs含ABI/AI契约/验证记录及快速上手。这是路径索引，未宣称全部已复制。历史编译/Rust/Cargo/target证据有则保留，完整盘点未确认。重复调度与资源窗口过程合并为上述事实。



### 最终回执与未完成迁移（2026-12-16）

本轮20个已覆盖来源删除调用只有A37 `01a27a62-811b-7dc1-ba97-c6ab488d4df6` 返回 `deleted:true`；其余19次全部no-match，不能计删除。A17许可与A20旧成功表和后续交接相冲突，状态待核；A41只计Original owner已确认的一次成功删除。A37双线覆盖已确认，由Studio唯一owner删除。

D盘副本本轮删除0个/0字节。未找到完整迁移manifest；E盘目录仍通过.git指向共享 `D:/Melody/untamed/.git/worktrees/Music-Studio`。候选与E盘545路径同hash、16路径不同，故不是完整重复副本。共享Git/live worktree/dirty补丁/失败证据/运行依赖均保留。独立Git bundle、最终Demo/论文与Rust/Cargo完整清点未确认；D:/Wu深层扫描超时，E:/tmp-work深层未完成。

两份dirty补丁：`preserved-source-deltas/candidate-949e4cf/dirty.patch` 39873字节，SHA256 `937300FC18F172742401BF8DE5CBE539485F4EC440D1EB54D72AD1CA86791026`；`preserved-source-deltas/feature-sound-studio-ai-dj/dirty.patch` 32866字节，SHA256 `FD1526DC22A85AA1C182A86818355E099E27671777A1266CDC45600AD950F11C`。

## 收口回执补充

截至收口可去重核实的历史来源删除：归档旧表确认 20 条；A21–A43 批次先前确认 17 条（A21、A23–A27、A29、A31、A33–A36、A38–A40、A42–A43）；本轮 A37 成功 1 条；A41 由 Original owner 确认成功 1 条。共 39 个不同来源 ID，A41只计一次。另有本轮20次直接调用中19次no-match，ID见完整历史压缩件，不把no-match计为删除。A17许可、A20启动旧deleted:true表项与本轮no-match状态冲突，仍待原始回执核准。A37由Studio writer唯一删除owner完成；混合04 `01a2752a-5d37-7100-bc40-2b1e887fb345` 尚未获得Studio完整摘要，保留来源。

迁移与清理：E盘Studio目录当时571 files / 25,005,891 bytes。candidate dirty patch 39,873 bytes SHA256 `937300FC18F172742401BF8DE5CBE539485F4EC440D1EB54D72AD1CA86791026`；feature dirty patch 32,866 bytes SHA256 `FD1526DC22A85AA1C182A86818355E099E27671777A1266CDC45600AD950F11C`。没有完整迁移manifest且源码树存在差异，故D盘清理本轮0 files / 0 bytes。D:/Wu深层扫描超时，E:/tmp-work未完成；E盘工作树仍依赖共享D盘.git，未迁移或删除。

完整压缩前档案副本保留于 `evidence/archive-history/pre-core-closeout.md.gz`；归档重写前原档SHA256 `77533e5e4a626928cf2805de031153a89ff8649cd043cf8c7eb0cecf0c092bac`。


### A10与计数校正
A10来源 01a27a3a-e101-7a60-bc33-eb175ec49abe / turn 01a27a3a-efc9-7db1-aecb-f92e5b87a017；helper 01a27cd4-0179-7e31-b643-6a204a668154 / final turn 01a27cee-fc3f-7a82-9579-82f4e48a4622。949e4cf integration只读审查：EQ旁路局部保存原开关并持久化关闭，正常关闭恢复，异常终止可遗留关闭状态；同音量A/B按钮固定禁用，无处理器、状态捕获或响度配平接口，独立归一化不等同A/B。未build/test/GUI/播放/论文。完整helper快照 E:/My_New/Music-Original/evidence/conversations/helper-a10-routing.json.gz。
删除计数保守历史基数37（旧表20扣A17许可/A20争议2 + 后续17 + A37一次 + Original执行A41一次）；此前39包括两争议，不作为已确认数。本轮新增另按真实回执。


### 完整历史来源ID索引
01a2709b-41ea-7101-baa7-8c237709d00f
01a2788e-8018-7851-98da-3ac318d735b9
01a277e1-6b80-7251-aa60-071192111fad
01a27a24-092d-7fd0-813d-e58a940ef754
01a27a1d-9dbe-7003-b5fd-3d7b639ac8b9
01a27a32-33e4-7d72-ae99-fbf8a71bb361 / 01a27a32-4fbd-7022-b16b-1a2418f4ef2a
01a27a36-1498-7642-966b-e5158f9899a6 / 01a27a36-283b-7443-8bf6-30a52102389e
01a27a37-8724-7442-ab32-f25fab473c23 / 01a27a37-9266-79e2-add4-511a2a9ccb8e
01a27a3b-0c40-7dc1-a736-172640aa480c / 01a27a3b-1a02-79f0-9aed-f48ba557f92a
01a27a3b-4532-7320-ba9a-0cf44cf9ed9e / 01a27a3b-5c73-7ff2-9e8c-5536784aeab8
01a27a3b-774b-78a3-81d7-fb3760764d37 / 01a27a3b-8d2f-7092-af73-3e77a3ff7654
01a27a58-f5e4-78b1-b2cf-8cbefe1bff21 / 01a27a58-ff33-75d1-9eda-c4a335d433e5
01a27a58-4985-7940-b9b2-c676d3f2a1cf / 01a27a58-5f36-7e53-9dd0-33c5369f21ea
01a27a48-8a19-72c0-8cbe-4f9bc1c8ef75 / 01a27a48-aad9-7a92-8beb-b7da5aa02e7b
01a27a3f-33b7-7ea1-b50a-1b4f59c80da3 / 01a27a3f-5e85-7a13-9a1f-7ea702911674
01a27a3e-0af6-7f31-a235-80c592760214 / 01a27a3e-155f-7191-8d95-c35edc80560d
01a27a45-2558-71d0-9dc7-499f5012c701 / 01a27a45-6e8b-7731-9741-a8af8a9fe40b
01a27a46-2115-7122-a9eb-d852cf94f690 / 01a27a46-314a-7f13-9e0b-70dac1898dc6
01a27a3e-9188-7553-81df-3301ec033b53 / 01a27a3e-bb84-7af0-809b-bfe5aeaae43e
01a27a44-8a52-7130-8ea3-34e626e258b8 / 01a27a44-f2c6-7561-afcc-3020af939247
01a27a42-1962-7e50-b0a2-3840c290e4d1 / 01a27a42-5336-7170-8c0f-fbbcbd663786
01a27a45-c5d2-7381-8424-8fbad5ce8f88 / 01a27a45-d1e1-71f2-9d7c-4e71e32d84c6
01a27a4a-1568-7e73-8c07-6172267696af / 01a27a4a-21ad-7873-9eac-f75f0176c9d9
01a27a49-aabb-7a21-a1c1-3d2657a1bec2 / 01a27a49-d642-79e3-baf0-70110cee7444
01a27a48-f898-7de0-9f31-788215f11ab1 / 01a27a49-47b4-7343-91bb-055fac8797fc
01a27a4f-e229-7361-a804-c636bd64f0d6 / 01a27a50-3868-7cd3-85d9-c08fa963d8ad
01a27a50-8ba2-7a50-8d1c-df8235968bfd / 01a27a50-c22a-7a32-9304-e7d25bd6ecaa
01a27a51-2e9f-7ef1-801c-ab255a225c8c / 01a27a51-99b5-7ca1-a5d2-eddbf747ed73
01a27a57-fa80-7ec0-8376-4f9394232dc6 / 01a27a58-1469-7fb1-82bc-c2db973171b1
01a27a58-cb27-7342-ba37-caa4681be40a / 01a27a58-df38-71a2-aca9-f8ce5e6f8612
01a27a58-75df-7280-aa4a-29d6df9ca283 / 01a27a58-81c7-7252-ab1e-c4edf57ff4c4
01a27a62-9522-70e1-9e93-ac0aec7117f2 / 01a27a62-9717-7222-b95d-47182ecb99bb
01a27a62-99a1-7f93-a72b-8dca5bc03b42 / 01a27a62-9b3e-7fd0-ac16-a7256649234a
01a27a62-8a29-78b3-b7db-1e455e9646f9 / 01a27a62-8c2a-7050-b489-489f7eadc99e
01a27a62-811b-7dc1-ba97-c6ab488d4df6 / ababe541-424d-4342-a95f-8cf277b4ee27
01a27a64-74bd-7af0-a4a6-77e220613a7c / 01a27a64-761c-7382-a87e-9bc5d2f9f41d
01a27a64-70c6-7070-912e-b32fa1afa901 / 01a27a64-7235-72c3-95b1-3f5447fd4327
01a27a65-c000-7312-b1de-ec66146eb9b7 / 01a27a65-c256-7093-a682-ee2706f487f4
01a27a65-bc33-7f23-ab30-ac8fb93d2d2d / 01a27a65-bdcd-7a92-9853-5c32cbe852c5
01a27a65-b47a-7d73-915a-c4e91e4fbb20 / 01a27a65-b632-7263-b43f-6e793ad415a3
01a27a65-b873-7230-a5f1-76a207279aff / 01a27a65-b9cd-7190-a499-9f0a3b3d5c95

### 最新新增删除回执
本轮真实deleted:true新增21条：A37来源、A10来源，以及A10和18个已覆盖单来源摘要helper（共19个helper）；精确ID及原工具结果见 `evidence/conversations/deletion-closeout.json`。Original已删除A28/A41/helper不重复计。保守旧来源累计38条（含跨线A41一次，不含A17许可/A20两个争议），助手对话另计19条；全量剩余历史清单未重扫，不虚报只剩愿景。混合04和A0调度未完整覆盖者保留。Studio愿景保留，当前writer保留。


### E盘重复证据清理｜2026-12-16
经长度与SHA-256匹配，删除Studio目录中的重复副本 `evidence/conversations/01a27a65-b873-7230-a5f1-76a207279aff.jsonl.gz`（148566 bytes，SHA256 BA654E04EB76DBCE790DA47E063B37DF18FA9508564152423F916B995B007367）及 `helper-a10-routing.json.gz`（5753 bytes，SHA256 0B1C51D577296FEEB99F91EC9636B3E7D7847CE365AC39F2F398C70D3D9A775E）；Original目录对应原件留存。合计2 files / 154319 bytes。E盘可用空间从14597541888增至14597697536 bytes；D盘可用空间未变，D盘项目副本本轮删除0。其他大于1MiB的可再生bin/obj/target/temp或压缩包未发现。
