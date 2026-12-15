# WhaleDeck Agent RPC 契约

## 1.105 网站域名验证

开发版的 `WebsitePublicationService.Http01` 用于手动申请证书。启用网站服务并通过本机运行环境检查后，Agent 会声明 `websites.acme-http01`。客户端同时要求现有的网站发布、证书传递和 HTTPS 能力。旧 Agent 不接收验证请求。

| 操作 | 作用 |
| --- | --- |
| `Open` | 依据已发布的网站清单、本机端口和当前配置版本启动一个临时响应程序。 |
| `Refresh` | 用原租约编号和打开请求的摘要续期，重新检查主机登记和配置版本。 |
| `Close` | 只关闭本次验证，不会关闭后来启动的其他验证。 |

每次调用都需要独立的短期授权，签名包含方法和完整请求摘要。一次授权最多维持 40 秒，总时长最多 10 分钟。签发账户和证书私钥不通过这个接口传递。协议见 [website_publication.proto](../src/WhaleDeck.Contracts/Protos/website_publication.proto)，测试条件见[域名验证记录](qa/WEBSITE_ACME.md#面板接口agent-和-nginx-联调)。

## 历史记录

2026-11-05：1.56协议候选3725aa7的CI已12路成功。回收独立原生探针和wire/Root/HDD证明已冻结，自包含包通过；当前1.55的专属能力拒绝已只读验证，操作帧0，不代表安装态RPC成功。固定当前进程规划和原operation/恢复新job绑定，安装父门禁与实机操作继续待验。[探针与准确边界](qa/CONTAINER_FILE_RECYCLING_PROBE.md)。

2026-11-05：**候选协议1.56，尚未安装**。新增`ContainerRecycleService` Plan/Apply/Inspect/Discard/Restore及`docker.files.recycle`，完整请求/消息类型与方法独立签名，Unknown源事实用optional bool保留未证明；Restore携带新job并引用原Root记录。SDK明确协商1.56能力，固定helper先绑定Ready Invocation再提交正文，原件丢失/取消以围栏和Unknown处理。5149 Unit/518工具/141安装检查通过，均不能替代安装态签名RPC与真实业务页面；当前运行版本仍34153d2。[候选协议与准确验收边界](qa/CONTAINER_FILE_RECYCLING_RPC.md)。

2026-11-04 b880208六组件及实际运行映射同源、安装核验通过；不增加协议/能力。新真实取消止于预检，无execution或Root/HDD写入，不能称为新的Agent Discard/进行中中断验收。旧153/98HDD保持，真实进行中矩阵仍待。[覆盖、真实取消和认证补验及边界](qa/CONTAINER_RECURSIVE_ACL_AUTH_RELEASE.md)。

2026-11-04 产品仍c020c24/1.53，七类实际页面驱动已留8聚合/32子HDD（含额外首default）；共享回执/完整子计划与原字段实际核对，不重放原ID。三批总门禁失败，取消尚无执行，无新协议或capability；旧Root原件保持，不把只读补核改成原浏览器正常结束。[真实分项、三次失败与修复候选](qa/CONTAINER_RECURSIVE_ACL_REAL_UI_PARTIAL.md)。

2026-11-04 c020c24正常覆盖后，两宿主实际exe/DLL映射与六组件/HTTP同源，安装validator通过，沿用1.53。没有增加RPC/capability或重放已完成的原生文件操作；本批不把安装检查冒充新的真实业务RPC/HDD页面整链。[标准发布、生产迁移与未验边界](qa/CONTAINER_RECURSIVE_ACL_RELEASE.md)。

2026-11-04 递归ACL管理员API/Vue候选c020c24已接现有Workflow和1.53协议；本批不新增RPC、capability、helper、签名域或安装。原登记、确认、取消及异常明确处置均走已实现专用业务，不由Controller或浏览器直接访问Root/Docker。回环/浏览器夹具不能替代安装态RPC与真人整链；后续准确CI、标准覆盖与实际文件/HDD验证。[候选、失败与未验边界](qa/CONTAINER_RECURSIVE_ACL_API_UI.md)。

2026-11-04 递归ACL持久化候选224f57c通过真实隔离PG：新增真实仓储/EF迁移20261103235841、18CHECK及不可变历史/回执MAC、双Job/outbox/审计原子事务、租约与原Started；9类旧容器写入+宿主锁对称共享fence/路径预算，DI/Worker与取消路由已接。新类型专属原生阶段实际执行，1宏门禁无跳过通过、两库/SDK清理成功、外部投递0；合成Agent回执/身份/测试时钟不冒充真实Root或进程重启。4649Unit/491Integration（7默认原生跳过）、8范围/3状态工具及Release零警告错误通过，34源码SHA与三候选CLI来源核对。运行前后11核心/两宿主7cb3935、7配置账本、153/58HDD字节九字段保持、活动0，生产新表实际缺席。尚无生产迁移/新Worker运行/公开API/Vue/真人整链；下一批管理员API与页面再CI/标准覆盖和实盘签收，故障/递归恢复/删除及其余59项继续。[真实DB分项与失败/未验边界](qa/CONTAINER_RECURSIVE_ACL_PERSISTENCE.md)。

2026-11-04 递归ACL内部编排候选0168d5b/4b01148完成：独立意图/规划与执行Job绑定、四业务MAC域及确认、首次await前命令/续租前计划深快照、SameCommand及null/empty/零值、有界列表先验证；当前权威身份/取消/租约/期限、原ID先查后封存不重放、Partial/Unknown明确处置及独立ReceiptHash保留实际事实。最终Release0警告错误、149新增专项/4649Unit及490Integration通过（7默认原生跳过）、8范围；11源码SHA与候选CLI来源4b01148核对。显式内存仓储/Gateway夹具，尚无真实Repo/迁移/共享路径保护/Worker/公开API/Vue或真人整链；不算永久业务已上线。只读前批安装基线保持：两宿主7cb3935/1.53、四容器/账本28062da、11核心healthy、7配置账本和旧145/23元数据保持、总153/58、活动0。上轮c05bae1已远端同步；下一批真实PG持久化/全写入屏障再页面整链，维护连续性/递归恢复/删除及其余59项继续。[代码、失败及准确边界](qa/CONTAINER_RECURSIVE_ACL_BUSINESS.md)。

2026-11-04 递归ACL安装态分项通过：7cb3935准确CI12路成功后标准构建/安装，两宿主实际7cb3935、minor1.53，四产品容器/账本仍28062da。31c2249冻结探针与独立验收源码，新独占实盘8场景7完成/1写前取消、18规划/8操作拒绝、7聚合/28子项HDD与43响应逐项核验；完整字节/inode/owner/mtime/普通属性/非目标ACL及迟到不重写、准确清理通过。旧单项ACL9场景8完成/1取消及独立兼容核验通过，普通HDD总153/原145保持，递归总13聚合45子项（含前批6/17）。73递归探针检查/8范围、Release零警告错误通过。11核心未重建且healthy、7配置与账本保持、NOPASSWD保留；维护安装会重启两宿主，无全窗口零中断签收。尚无永久业务/Worker/API/Vue/真人身份整链，Partial/Unknown等安装态故障、递归恢复/删除和其余59项继续。[实机、版本和未验边界](qa/CONTAINER_RECURSIVE_ACL_AGENT.md)。

2026-11-04 递归ACL专用协议候选ae3cab5已接：minor1.53/四方法独立全消息签名与cap协商、file/null和directory/empty wrapper presence、aclType/逐项计数绑定，固定受限传输及安装验证。4500 Unit/490 Integration（7默认原生跳过）、506 Linux-root/8范围/5CLI与Release通过；无新业务表/迁移/公开API/Vue，未安装或签收真实RPC。当前仍28062da/1.52；原生探针/标准安装与签名HDD兼容后再全业务。[候选和准确边界](qa/CONTAINER_RECURSIVE_ACL_RPC.md)。

2026-11-04 递归ACL内核候选b62d099已完成真实容器/HDD分项：独立ContainerRecursiveAclMetadata/EntryMetadata，access分文件/目录目标、default目录写/文件原access noChange；6聚合/17子项原件、Partial/Aborted只观察裁定/不续做及独立核验通过。未安装、未新增协议minor/RPC/SDK/业务表/迁移或API/Vue，不把候选Root/HDD当永久业务/真人页面；运行仍28062da/1.52。后续专用协议与最小授权传输再实际安装，保留既有ACL/递归chmod-chown域。[候选与未验边界](qa/CONTAINER_RECURSIVE_ACL_ENGINE.md)。

2026-11-04 28062da已标准覆盖并以新资源真实签收恢复来源卡片及旧1.52契约整链；本批无新RPC/capability/产品sudo，13相关安装helper逐字核对，主/独立来源与Root/HDD及迟到不重写通过。摘要本身只读SQL，不新增Agent方法。 见[实际来源UI与发布边界](qa/CONTAINER_ACL_RECOVERY_SOURCE_REAL_UI.md)。

2026-11-04 恢复来源展示候选（未部署）：本批新增BFF管理员只读摘要和Vue卡片，不新增Agent RPC/capability、协议minor、宿主helper或sudo权限。摘要使用原持久化来源的完整性校验，不重新调用Agent/HDD；原恢复写入前的真实来源核验与Inspect/Discard流程保持。候选测试不是新的签名RPC或磁盘验收。 见[候选与验收边界](qa/CONTAINER_ACL_RECOVERY_SOURCE_UI.md)。

2026-11-04 实机接续：b69302b不重发，恢复写后同CID实例变化与原正常退出组合、不同管理员明确处置和跨容器目录保护通过；PID/StartedAt变化但原实例/来源及Root Unknown/null确认不改，133旧HDD原件保持。无新生产schema、RPC或授权扩大，见[实例变化事实与未验](qa/CONTAINER_ACL_RESTORE_INSTANCE_CHANGE.md)。


2026-11-04 接续实机：b69302b不重发，恢复写后目标消失的Unknown/不同管理员明确处置与跨容器目录延期释放已验收；canonical来源和恢复专属审计/原执行Failed、Root Unknown与null确认保持，管理员通用面板尚无来源专属展示。无新协议/生产schema/授权，见[实际证据与范围](qa/CONTAINER_ACL_RESTORE_UNKNOWN.md)。


2026-11-03 接续实机证据：b69302b不重发，历史恢复写后Agent重启及原任务摘要/正常退出、独立核验通过；当前Agent1772448、维护1688513，152维护样本正常，旧128份HDD元数据保持。来源捕获缺Job证据的首轮失败与工具修正保留，无新协议/数据库schema或授权扩大，见[真实事实与未验范围](qa/CONTAINER_ACL_RESTORE_POST_AGENT_RESTART.md)。


2026-11-03 实际接续：b69302b限定历史GET超时/软分页修复已标准覆盖，六组件与16helper同源、生产恢复列/18CHECK保持；公共8080完整128份读取及真实Vue恢复写后移组/停用、独立只读复核通过。Agent最小授权/user NOPASSWD保持；无新协议minor或数据库schema。失败探测和独立账号检查重叠分别保留，其他故障、递归ACL/恢复及删除仍待，见[实际发布与范围](qa/CONTAINER_ACL_HISTORY_TIMEOUT_RELEASE.md)。


**2026-11-03 历史读取超时修复候选，未安装**：实际124份扫描经内部Gateway4.972秒200，经维护入口5秒被截503维护HTML。b69302b增加限定历史GET代理35秒预算与3秒软分页/原5秒硬截止，不改1.52协议、RPC字段或Agent授权；32Root与真实HDD候选两页保持原件通过，不是安装态RPC或真实页面。运行仍cad6182/1399935与维护1214273；写后移组只保留实机分项，停用与完整批次未过，待覆盖后复验。[证据](qa/CONTAINER_ACL_HISTORY_TIMEOUT.md)。

**2026-11-03 历史恢复写后取消/Worker中断实机分项通过**：仍cad6182/1.52，无新增RPC/安装/权限。目标ACL已写但Root仍Applying时取消或强杀原Worker，产品5.278/0.114秒停helper，强杀等原租约87.034秒/41样本后原执行Succeeded/Completed；旧来源/新当前前像保持，固定helper迟到原Apply只重放原回执（非新签名RPC）。正确恢复wrapper/原上下文退出、独立核验和准确清理通过，Agent1399935/维护1214273保持；其余切点/故障继续。[证据](qa/CONTAINER_ACL_RESTORE_POST_CHANGE.md)。

**2026-11-03 恢复写入前强杀/Agent重启实机分项通过**：无新增RPC/安装/能力，仍cad6182/1.52。产品0.109/0.012秒结束原helper，Worker原租约86.846秒/41采样后恢复，源/全部权威hash和原前像保持；Agent1214295→1399935、维护1214273不变，153次维护采样200/Ready。原任务Failed/Interrupted、Root Aborted，正确恢复wrapper/原上下文退出、独立核验及准确清理通过，其他切点/故障、递归ACL/删除继续。[证据](qa/CONTAINER_ACL_RESTORE_RESTARTS.md)。

**2026-11-03 历史恢复实时撤权RPC/HDD切点实机通过**：仍cad6182/1.52，无新增Agent安装或能力。两新资源恢复当前原件已备份、尚未写ACL时准确移组/停用原身份，产品4.938/4.858秒结束绑定helper，原执行Canceled/Aborted，旧来源/当前前像及源保持。独立核验、实际失权页面/准确清理通过，原Agent1214295/维护1214273保持；Worker/Agent重启、写后/Unknown、递归ACL等仍待。[证据与范围](qa/CONTAINER_ACL_RESTORE_REVOCATION.md)。

**2026-11-03 恢复写入前取消/退出实际RPC/HDD故障分项通过**：仍cad6182/1.52，不新增RPC/安装/Agent授权；工具7990b84精确绑定已备份当前ACL而未写目标的自有helper，由产品5.434/5.575秒中止，两原执行Canceled/Aborted，旧来源/当前前像HDD分列保持，独立核验和准确清理通过。仅Worker正常停启，Agent1214295/维护1214273保持；其余恢复撤权/重启/写后/Unknown及递归ACL等继续。[严格证据](qa/CONTAINER_ACL_RESTORE_FAULTS.md)。

**2026-11-03 ACL历史恢复cad6182已正常部署/真实常规整链签收**：复用原ACL写入/历史只读RPC与1.52能力，无新增Agent授权；六组件同源，Agent1214295/维护1214273，安装后宿主validator通过。新独占9基础+6恢复的真实Vue/Worker/签名Agent/HDD及独立核验通过，5新当前ACL原件与旧来源分列、23恢复审计保持。进行中恢复故障/递归ACL等仍待，不将普通页面签收替代故障验收。[本批事实](qa/CONTAINER_ACL_RESTORE_REAL_UI.md)。

以下旧日期条目保留各自当时的版本与“未部署/未验”边界，按时间顺序阅读，由上条本批记录接续，不作为当前运行状态。

**2026-11-03 ACL历史读取身份修复5423433候选，未安装**：原dev/inode重开比较可因inode复用漏检；现持有原FD并比较原/新目标完整九字段，包含同inode元数据变化，失败关闭FD且不返回历史。协议仍1.52、只读能力及租约/权限不扩；30历史/469旧文件隔离回归通过，新真实恢复门禁及29证明完成但未执行，安装态RPC/HDD待发布核验。[CI事实与下一步](qa/CONTAINER_ACL_RESTORE_RELEASE_PREPARATION.md)。

**2026-11-03 ACL历史恢复API/Vue候选3fd7f5f，未部署**：前端选择capture/digest，经C#新恢复计划/原确认取消和既有1.52历史Read及ACL Plan/Apply/Inspect/Discard；无新RPC/minor/root权限或schema。4361 Unit/488 Integration（7默认跳过）、1059前端Unit及类型构建lint通过；身份/Agent/仓储和页面API均夹具，不作真实签名恢复/当前ACL原件HDD证据。生产仍08b2bb8/1.52和原宿主PID、11核心healthy。[候选、失败与后续真实门禁](qa/CONTAINER_ACL_RESTORE_WEB.md)。

**2026-11-03 ACL历史恢复内部候选47e3ba1，未部署**：不新增protobuf/minor/Root权限；恢复来源适配器沿用1.52签名Read并严格区分来源NotFound/Aborted与依赖/权限错误，新的ACL规划/确认/执行仍调用原Plan/Apply/Inspect/Discard。完整来源进请求MAC，首次写入前重新核验，原执行回执观察不依赖历史在线；先留当前ACL原件仍须由真实Root/HDD恢复整链证明。4361 Unit/463 Integration（7默认跳过）及双隔离PG完整门禁通过，快照/回执为合成，非新安装态RPC或真实恢复；产品仍08b2bb8/1.52与原PID。[候选和边界](qa/CONTAINER_ACL_RESTORE_PERSISTENCE.md)。

**2026-11-03 08b2bb8/1.52历史业务常规页面已真实签收**：正常覆盖六组件同源，真实Vue两List/八Read经独立签名Agent/HDD与10持久审计逐轮验证，原件不变，普通/匿名各两路拒绝及原两上下文正常退出/独立核验通过。无新Agent方法、权限或历史恢复，进行中故障仍待；前两工具失败保留。[实际整链与边界](qa/CONTAINER_ACL_HISTORY_REAL_UI.md)。

**2026-11-03 e83bad0只读业务/API/Vue候选已接入，未部署**：管理员两GET继续调用已安装1.52独立签名List/Read，不新增Agent方法、写权限或恢复动作；RPC前/后及审计后重新检查人类权限与原登录。冻结4343 Unit/463 Integration（7原生跳过）、1042前端Unit/89夹具页面通过，不冒充真实人类页面或HDD业务整链。[候选与下一步](qa/CONTAINER_ACL_HISTORY_WEB.md)。

**2026-11-03 ACL历史1.52安装态已通过真实签名RPC/HDD与独立核验**：宿主及原生探针冻结2ef06f0，唯一正常安装Invocation0552122d971a42f8a925b5455217fa89成功，Agent561098/维护561094及映射来源同源；应用仍0478262、11核心ID/镜像/StartedAt不变且healthy，无迁移/全栈发布或回滚。新独占9旧ACL操作留8份HDD，真实List10页/Read8份、29边界拒绝、源/Root/HDD全字节与身份保持、精确清理及独立Passed；实际只读unit仅DAC_READ_SEARCH/SYS_PTRACE与读租约目录可写。错Invocation拒绝/准确停止及stdin EOF两控制分项、旧所有者/两递归签名能力主与独立兼容通过；58 C#专项/8探针proof/构建语法通过，无新前端/Authentik页面。HDD同device非异盘，控制前置不冒充进行中RPC取消；历史业务/API/Vue/恢复及其余59项继续，整项完成率不提升。[真实来源、原件与未验边界](qa/CONTAINER_ACL_HISTORY_INSTALLED.md)。

**2026-11-03 ACL历史1.52签名RPC/SDK与受限只读传输候选6013aa1通过，未安装**：新增独立List/Read、全请求/方法/Subject/Trace与分页/捕获绑定、一次性短时能力；显式0/false存在位及严格输出校验，SDK必须minor≥52/专属能力，无写入降级。固定helper仅两读取动作，只有读租约目录可写、cap仅DAC_READ_SEARCH/SYS_PTRACE，安装/校验源码接入但生产未运行。冻结Release零警告错误/来源6013、4343 Unit/432 Integration（7默认原生跳过）、58新C#专项/28历史传输root/431旧文件/57维护/5安装预览通过，初编译/旧51断言/无匹配及收集器PATH失败保留。运行仍0478262/1.51、315250/315245及11核心healthy；无新实际RPC/HDD/业务/UI，不复用前批实盘补签。[候选、安全与后续](qa/CONTAINER_ACL_HISTORY_RPC.md)。

**2026-11-03 ACL历史只读内核候选818396e/891acf4通过，未安装/未恢复**：复用独立container-acl-v1真实HDD原计划，新增完整校验/预期摘要/当前容器路径绑定及有界版本分页，隐藏owner/raw plan/原inode与属主字段；无CLI/写入/恢复或权限扩展。15 Linux-root新专项及431旧容器文件回归通过；冻结候选实际新独占容器5捕获/5查询、7页/独立5HDD-Root及准确清理通过，11核心/宿主0478262/1.51与315250/315245不变，源与HDD同device不算跨盘。库存计数/版本全局，只有条目正文按CID路径过滤，不签多租户统计隔离；签名RPC/C#目录/管理员API/Vue及历史恢复仍待，不把root候选当人类页面验收。[来源、安全、实机分项与剩余](qa/CONTAINER_ACL_HISTORY_READER.md)。

**2026-11-03 0478262维护确认框修复已部署，真实Auth页面严格复验通过**：真实134fd25确认框实际是英文Cancel/OK（按钮在视口内），修复为中文取消/确认更新/确认回退、取消关闭正常返回及长计划滚动，14生产构建预览/993前端单元/类型构建lint通过；唯一标准覆盖Invocation8c8978188447476e9dd888cef34b1f79成功，六组件0478262/1.51，Agent315250/维护315245，current0478262/previous134fd25/pending空、11核心healthy/8数据库与配置sudo保持。QA37dbe58新账号真实管理员4版本卡/4预检取消、Agent页、普通5路403/两页隔离、两原上下文正常双端退出及6匿名401、11真PNG与独立指纹/准确清理通过，执行POST0；验收器错误role及早期失败原件保留，最终57离线门禁通过。未验安装态强杀/真实应用回退/物理冷启动/新文件HDD写入，P0-05/59项不升整项完成。[修复、真实页面与边界](qa/PLATFORM_MAINTENANCE_REAL_UI.md)。

**2026-11-03 P0-05新维护工具已安装，134fd25真实正常覆盖及权威历史通过**：七固定来源受控交接不重启原宿主/容器后，只启动一次标准update（Invocation9e1f5d033b5f4538843bcb7a76711663，12:55:03–12:59:31/268秒），六组件及实际进程映射/HTTP均134fd25/1.51，Agent253100/维护253095；真实账本current=134fd25、previous=306f646、pending=null，原错误previous字节留legacy，完成Root回执正确。11核心healthy/8数据库平台ID-镜像-StartedAt不变，配置/能力/sudo保持；47相关测试、安装前后validator、真实锁忙/Agent权限隔离及已安装维护二进制隔离状态验证通过。216实际维护HTTP样本均200但观察器超时空窗保留；**没有新Authentik/文件-HDD页面或物理冷启动/真实手动回退验收**。P0-05和59项仍部分实现，不自动回滚/重启。[安装、真实历史与未验范围](qa/PLATFORM_CONTROL_INSTALLATION.md)。

**2026-11-03 P0-05维护工具强杀恢复候选1176084/4eb4d15已验证，尚未安装**：新增root私有持久检查点、三固定工具完整核验/原子恢复、独立boot/timer与ExecStopPost，installer共用发布锁且手动恢复保留当前runner；恢复不执行Git/Docker/安装器或应用，不自动回滚。47相关测试、11构建回归、5安装CLI及语法通过；原样模块在两场景隔离systemd沙箱验证强杀退出钩子、锁忙跳过和影子/run丢失后恢复，最终11核心完整身份/StartedAt及两服务PID不变。**合成账本和影子目录不等于生产升级/恢复或物理冷启动验收**；生产仍306f646/1.51、Agent4135740/维护4135726，新工具/账本未安装或创建，旧错误记录保持，P0-05/59项不提升完成。[实现、原件与未验边界](qa/PLATFORM_CONTROL_RECOVERY.md)。

**2026-11-03 P0-05可信发布记录候选463e19e/1811bd3已验证，尚未安装**：不再把checkout HEAD当上一版，新增root私有原子账本，从六组件实际来源初始化；只在发布完成且实际来源一致时晋升，失败/重试/同版重发保留原记录，手动恢复选择可信记录且不降级数据库。旧previous保留为legacy证据，兼容文件不再是权威；状态原子写入且不跟随目标符号链接，前置拒绝不改已有健康状态。30新隔离测试、11冻结构建/来源回归、5安装CLI及语法通过；包含两个真实临时子进程强杀，不是生产恢复演练。实际只读六组件探测通过，运行仍306f646/1.51、Agent4135740/维护4135726及11核心healthy，生产账本未创建/工具未安装/原记录未改。真实升级、手动恢复强杀/冷启动控制入口及完整P0-05仍待闭环。[实现、失败与真实验收边界](qa/PLATFORM_REVISION_HISTORY.md)。

**2026-11-03 306f646覆盖及ACL旧版本预检拒绝已实机通过**：原唯一Invocation d38034cfaba24730ac1fe1acae325829在10:50:22成功结束（约1690秒），下载EOF/软件源超时后同次构建完成，无重复发布或回滚；六组件CLI/镜像/HTTP与实际宿主exe/DLL映射一致，Agent4135740/维护4135726、协议1.51，11核心healthy/8数据库不重建/无新迁移，配置和开发sudo保持。冻结2435d44/proofVersion1新资源只改准确FD的mtime，原Vue旧版本被真实预检拒绝：Failed/VERSION_CONFLICT、1规划Job/2审计，执行Job/Root/HDD均0，不能把null说成已修改或未修改的执行回执。15字段SQL/API、320暗色/1440亮色详情、5真PNG、正常双端退出、普通3路403/匿名2路401、独立核验及准确清理通过；89离线本轮通过。剩余执行摘要/共享写入/磁盘路径、ACL递归恢复/删除与59项继续，P0-05旧previous-revision缺陷未修。[部署、真实证据与范围](qa/CONTAINER_ACL_STALE_PREFLIGHT.md)。

**2026-11-03 10:44标准覆盖发布进行中，尚未签收**：运行checkout已由user干净快进至306f646，仅启动一次`whaledeck-dev-publish-306f646.service`，Invocation`d38034cfaba24730ac1fe1acae325829`。宿主已为306f646（Agent4135740/维护4135726），API/Gateway仍447070e，11核心容器原ID/镜像/StartedAt保持且healthy，8数据库不变；私密配置与开发sudo摘要保持。容器镜像构建遭遇NuGet EOF与Ubuntu源超时，软件源安装已完成、NuGet仍重试；unit仍activating，运行中的Result=success/ExecMainStatus=0不等于发布成功。正确8080维护入口本段1052次采样均HTTP200/updating，未覆盖整个发布窗口。**无迁移/容器替换成功回执，新真实旧版本预检门禁未开始，不计部署或功能通过**。89离线边界/范围本轮重跑通过；目标59项不变。[唯一发布、原件和接续约束](qa/CONTAINER_ACL_STALE_PREFLIGHT.md)。

**2026-11-03 ACL预检失败摘要候选caa9c64已验证，尚未部署**：修正planning/Failed误显示“执行失败”，改为“预检失败，未进入 ACL 修改执行”，执行失败仍保留原语义；版本冲突文案不再假定已完成预检。993前端单元、8生产预览浏览器、89相关离线门禁及类型/构建/lint/格式通过。新增独占文件FD仅改mtime→原Vue旧版本预检拒绝的真实门禁、无执行/Root/HDD断言与独立只读核验，已接CI；**新真实门禁未运行，测试接口/临时文件不能替代Authentik/实际Worker与磁盘整链**。运行仍447070e/1.51、Agent3947643/维护3947551及11核心healthy，无部署/迁移/服务重启；59主项和25%–35%粗估不变。[候选、失败与真实验收待办](qa/CONTAINER_ACL_STALE_PREFLIGHT.md)。

**2026-11-03 ACL写后同CID实例变化已实机签收**：QA冻结d2ca69d/proofVersion4，产品仍447070e/1.51，无新增部署。仅重启本案容器一次，CID/镜像/绑定保持、PID4044343→4047348及StartedAt改变；旧计划/回执仍绑定旧实例、Root/SQL Unknown且aclConfirmed=null，实际已写ACL不回滚或续做。不同当前管理员真实320×600暗色页面先暂不处置再明确确认，两次任务摘要“未证明”完整入视口；跨容器目录四次自然延期[2,4,6,8]后同ID才发布。原Root/HDD/迟到Apply不变、3Job/7审计/9真实PNG、独立原件与准确清理、81相关门禁及11核心healthy通过。首轮Docker弃用提示导致断言失败和降级确认已保留，不计整体首轮通过；其他共享写入/磁盘/路径与摘要分支、ACL递归恢复/删除及59项继续。[实际失败、实例绑定与验收边界](qa/CONTAINER_ACL_INSTANCE_CHANGE.md)。

**2026-11-03 写后目标消失Unknown/处置摘要与447070e小屏修复已实机通过**：前两新资源在612f77c真实写后/Unknown/明确处置已发生，但Ack字段完整视口失败，原件与准确清理保留、不记通过。已补真实长错误码复现，447070e固定详情表格与长值换行并正常覆盖，六组件/HTTP/实际进程映射一致，Agent3947643/维护3947551、协议1.51，无新迁移。第三套全新资源严格门禁及独立复核通过：ACL已变后原容器移除，原Unknown/null/Root/HDD保持，另一管理员先暂不处置再确认，原Job Failed/Acknowledged，Unknown→Ack两任务摘要及“未证明”完整入视口，另一容器目录四次真实延期后同ID发布。75边界、27前端单元与8浏览器、9实际PNG/准确清理/11核心healthy通过；不记整体首轮通过。其他实例/磁盘/共享写入与摘要分支、ACL递归恢复/删除和59项继续。[失败、修复与真实证据](qa/CONTAINER_ACL_POST_UNKNOWN.md)。

**2026-11-03 ACL写后Agent重启及原任务摘要实机通过**：运行612f77c/1.51不重发，冻结47a1769/schema6的新独占资源在目标ACL已写/Root Applying且未回执时实际重启Agent；产品0.013秒停原helper，Agent3747527→3835700，维护3747520不变/153次HTTP200 healthy-Ready。原任务Succeeded/Completed、完整写后清单/1HDD与迟到同操作Apply不再变化；原预检Ready及执行Succeeded两份SQL/API摘要、320×600暗色真实详情和同上下文正常双端退出通过。独立原件/准确清理、48边界/范围与语法通过，11核心healthy。其余Unknown/实例/共享写入/摘要分支、递归恢复/删除与59项继续。[实机证据与界限](qa/CONTAINER_ACL_POST_AGENT_RESTART.md)。

**2026-11-03 612f77c已覆盖，ACL任务摘要真实常规整链通过**：标准update唯一Invocation689e10e7f8ba479ba2b0e97de386f33c成功，六组件/HTTP/实际宿主进程映射同源，11核心healthy、8数据库平台不重建；Agent3747527/维护3747520，协议1.51不变，无新迁移。冻结8c39d09的新独占资源九场景8完成/1预检后取消，17新摘要SQL/API/真实任务详情及1旧任务空态通过，原字节/两类ACL/xattr/8HDD、同上下文双端退出与准确清理通过。首轮独立观察器误读输出目录的FileNotFoundError保留，64f6d8b修正证据输入路径后只读复核通过，未重做真实写入。19边界/范围与语法通过；Unknown/处置等摘要分支及写后Agent/实例/跨写入剩余组合、ACL递归恢复/删除与59项继续。[实机证据与界限](qa/CONTAINER_ACL_JOB_RESULTS_REAL_UI.md)。

2026-11-03 ACL写后失权实机：8d93fbe原正快照余7163秒时移组/停用，约4.8秒停helper、原用户GET403及真实/forbidden或/login/私有引用清空；已发生ACL事实最终Succeeded/Completed，写后九字段/版本/迟到Apply保持、2HDD/4Job/8审计、独立原件与清理通过。不同当前管理员正常BFF只读GET200和HTTP双端退出通过，后续0b7d43c真实任务中心原执行ID/Succeeded只读页面与正常退出通过，管理写0/原SQL不变，完整结果摘要仍待。56边界/语法、6有效PNG、11核心healthy，运行仍633a2ca/1.51。[角色、历史与边界](qa/CONTAINER_ACL_POST_REVOCATION.md)。

2026-11-03 ACL Unknown严格复验：d977c7a新资源原容器准确消失，原页面正常退出后Unknown/null/原HDD与MAC/源保持；另一容器目录四次真实延期[2,4,6,8]，不同管理员小屏先暂不处置再唯一ACK，原Job Failed/Acknowledged、Root/HDD/迟到Apply仍Unknown，目录原ID才发布且Vue视口可见。52边界/语法、5 PNG、独立原件/清理及11核心healthy通过；首轮初始排队误计及视口不足已明确拒绝，非整体首轮通过。其他组合/递归恢复/删除继续。[实际失败与复验](qa/CONTAINER_ACL_UNKNOWN.md)。

2026-11-03 ACL写后实机：517c42a两新资源真实目标ACL已写、Root仍Applying时取消/Worker强杀，最终原任务Succeeded/Completed，未误报未修改；原字节/inode/属主/mtime/default ACL/xattr保持、实际新access ACL/ctime及写后九字段/版本在迟到原Apply前后不再改变。2HDD/4Job/9审计、42采样自然租约、原上下文退出/4 PNG/独立原件与准确清理通过；54边界/语法通过、11核心healthy，运行仍633a2ca/1.51。其他写后/Unknown/跨写入/递归恢复/删除继续。[写后事实与边界](qa/CONTAINER_ACL_POST_CHANGE.md)。

2026-11-03 ACL写入前重启实机：ed241e9两新资源Worker实际SIGKILL/原自然租约42采样和Agent实际重启/维护152采样均通过；产品0.116/0.015秒停helper、原任务Failed/Interrupted而Root Aborted，完整源/两类ACL/2HDD/4Job/8审计、原上下文退出及独立原件/清理通过。Agent PID3288068/维护3122598，运行仍633a2ca/1.51，11核心healthy。47边界/语法通过，写入后/Unknown/跨写入、ACL递归恢复/删除继续。[重启与实际租约](qa/CONTAINER_ACL_RESTARTS.md)。

2026-11-03 ACL原登录实时移组/停用实机：冻结f3ca007、运行633a2ca不重发；原正快照余7164秒以上，仅变更准确临时身份，产品约5.2秒停helper，旧任务403、原页面分别/forbidden和/login，引用键null、取消POST0。Canceled/Aborted、完整源/两类ACL/2HDD/4Job/8审计与独立原件/准确清理通过，四真实PNG/38边界与语法通过。仅写ACL前切点；重启/变更后/Unknown/跨写入、递归恢复/删除继续。[实际证据](qa/CONTAINER_ACL_REVOCATION.md)。

2026-11-03后续ACL故障实机：633a2ca不重发，78479ec两新独占资源在Preparing/HistoryVerified、尚未写ACL时真实页面取消/正常双端退出通过；原任务Canceled/Aborted、全源/两类ACL不变、2HDD/4Job/9审计、独立只读与准确清理通过，320×600暗色按钮在视口内。22离线与语法通过、未知登记/活动/Unknown失败清理保留源；11核心healthy，仅Worker正常启停。其余变更后/撤权/重启/Unknown/跨写入、ACL递归恢复和删除继续，不计完整权限。[证据与边界](qa/CONTAINER_ACL_FAULTS.md)。

- **2026-11-03 ACL已正常覆盖633a2ca，真实页面九场景首轮及独立核验通过**：唯一发布Invocation5761b5620b27452d925f196bb134537e成功，六组件/HTTP/实际宿主映射同源、生产ACL迁移17 CHECK应用，11核心healthy且8数据库平台不变，user NOPASSWD保留。冻结0668215/21依赖，以正常Authentik→Vue→SQL/Worker→Agent→实际ACL/HDD完成8成功/1预检取消，显式ID/权限0、mask/NoChange/default清空、完整2097159字节/原inode-UID-GID-mtime/非目标ACL/子项逐轮核对，8份原HDD与35审计/17 Job、原key/确认重试不重做通过。同原上下文正常双端退出、普通8路403/匿名4路401、CSRF/Origin及缺字段拒绝、9真PNG、准确清理与独立原件核验通过；源/HDD同device不算异盘。14离线及语法通过，前批单元/预览不冒称复跑或新CI全绿；真实进行中故障/Unknown/跨写入、ACL递归/历史恢复、删除及其余59项继续，不计完整ACL。[实际部署、原件和未验边界](qa/CONTAINER_ACL_REAL_UI.md)。

- **2026-11-03 ACL管理员API/Vue候选062e361已通过，尚未部署**：实际永久业务入口与容器文件/全局Unknown处置页面已接；access/default完整条目、显式ID/权限0、mask有效权限/模式、默认清空、原两类ACL/执行身份/不可变原回执与确认/取消/原key恢复齐接。根/条目/确认/处置严格拒绝缺失、重复、额外和错误类型，保留实时权威身份/原登录/CSRF/Origin与十方保护；首登记执行回复只允许原GET核实。4272 Unit/432 Integration（7默认原生跳过）、972前端Unit、Release零警告错误及类型/构建/lint/格式通过；43 ACL和156关联生产预览浏览器分两组全通过，18明暗PNG及5175实际字节来源核验通过。真实桌面页脚越界已修正，脚手架/断言失败保留；**测试身份/API/仓储/Agent不是Authentik/实际ACL/HDD业务证据，无发布或生产迁移**。下一步正常冻结覆盖与真实常规/故障整链，再ACL递归/恢复、删除和其余59项。[实现、失败和验收边界](qa/CONTAINER_ACL_WEB_UI.md)。

- **2026-11-03 ACL永久SQL/十方共享保护与专用Worker候选已通过真实PG，未部署**：72d678e新增EF仓储/迁移17个CHECK、双Job/Outbox/审计、90秒租约/CAS与原回执独立MAC原子保存/不可改；既有八类容器写入及主机锁双向路径/发布/预算保护齐接。c9c9265补通用Worker专用消息排除与通用重试拒绝，最终4272 Unit/364 Integration（7默认原生跳过）、Release零警告错误及10范围/状态门禁通过。冻结72d678e双隔离真实PG完整1执行/1通过/0跳过，独立原件/准确清理、11核心不变且healthy/8数据库平台不变、生产ACL表不存在通过；原回执/身份/时钟为合成输入，**不是实际Worker/Authentik/ACL文件HDD或页面证据**。无发布/回滚，前批4a58961/1.51安装RPC事实保留；下一步严格管理员API/Vue及正常覆盖后真实业务常规/故障整链，ACL递归/恢复、删除与其余59项继续。[候选、失败和证据边界](qa/CONTAINER_ACL_PERSISTENCE.md)。

- **2026-11-03 ACL内部业务候选41f02fb已验证，尚未接永久仓储/页面**：新增独立意图、原登录/实时授权/幂等ID、请求/计划/执行/确认/回执分域HMAC；ACL列表深复制与逐条比较、default显式清空/mask模式、三态与不可变原回执、先Inspect原ID/Started后不重做及Unknown明确处置已接内部编排。Release零警告错误、4270 Unit/363 Integration（7默认原生跳过）及8范围通过；首轮夹具Unknown回执未保留的1失败已修正并保留。**仓储仍是显式内存测试夹具，无EF/迁移、共享保护实现、Worker/API/Vue或真人业务验收，本批未发布**；4a58961/1.51实机RPC/HDD保持前批事实，不重做、不当作本批业务证据。下一步具体永久SQL/双向写入保护和隔离真实PG，再API/Vue及真实身份文件/HDD整链；ACL递归/恢复、删除和其余59项继续。[候选、失败与边界](qa/CONTAINER_ACL_WORKFLOW.md)。

- **2026-11-03 ACL Agent1.51已安装，真实签名四RPC/HDD及旧能力兼容通过**：正常覆盖后宿主实际4a58961，Agent PID2818452/MaintenanceHost PID2818448；API/Worker/Gateway仍b1fafed，11核心自安装前ID/镜像/StartedAt不变且healthy。新ACL运行4a/工具224f744分列，9操作(8完成/1执行前Discard)、13预检/4执行绑定拒绝、8HDD原ACL元数据、完整2097159字节/原inode-owner-mtime/非目标ACL/子项及每轮重放核对通过；首个旧ID真实签名Apply不重写。主/独立准确清理通过；旧所有者6操作、递归chmod4/递归chown4及各自独立HDD兼容通过。真实入口历史类错误和探针非法篡改预期错误两次失败均在ACL写入前，已修复、保留Failed及准确恢复；NuGet EOF标准重试成功，无缓存/凭据注入或审计降级。469 Linux-root/97 ACL C#/3探针/12宿主/5安装CLI/8范围及语法通过；最终维护healthy/Ready、idle/transient0、user NOPASSWD保留。仍无永久ACL业务/共享保护/Worker/API/Vue或真人页面，同设备非异盘。[安装、原件和剩余边界](qa/CONTAINER_ACL_AGENT_RPC.md)。

- **2026-11-03容器ACL独立RPC1.51/SDK/固定传输候选6a62027通过，未安装**：新增四unary方法、完整请求/方法/单次短时capability独立签名、显式ID/权限presence、原access/default ACL与目标mask模式/回执绑定；SDK严格协商major1/minor≥51及专属能力，旧chmod/chown不扩大。固定stdin/unit/准确Invocation停止、独立状态和安装/验证接入；无CAP_CHOWN/SYS_ADMIN，初始user namespace及准确FD statmount BY_FD证明非IDMAP，不支持/错误直接拒绝。冻结Release零警告错误且编译Agent来源6a62027；4132 Unit(96新)、363 Integration(7默认原生跳过)、468 Linux-root(12新)、12宿主/5安装CLI/8范围及语法通过。首轮2测试编译错误/只读汇总sudo PATH错误保留并修正。实际只读apps FD依赖支持、11核心及宿主PID/b1fafed来源不变且healthy、idle0；当前ACL文件/状态未安装，真实签名RPC0，无业务/Worker/API/Vue或真人页面，不重复ed50实盘。下一步原生探针/正常宿主覆盖及真实RPC-HDD拒绝/兼容，再永久业务页面/ACL剩余/删除及59项。[完整候选与边界](qa/CONTAINER_ACL_RPC.md)。

- **2026-11-02递归所有者Agent1.50已安装，真实签名四RPC/HDD通过**：冻结22906f5正常宿主覆盖，实际Agent PID2113282/MaintenanceHost PID2113274同源22906f5，标准validate/运行库/SHA/动态入口/user NOPASSWD保留通过。新原生四RPC在准确HDD树完成4操作(3完成/1执行前Discard)，含显式root 0:0、11预检/5执行绑定拒绝、完整2097159字节/原inode/mode/mtime/普通属性、每次重放原树与Root不改，3聚合/12子项HDD和独立准确清理通过。另旧递归chmod4操作及旧单对象所有者6操作与各自独立核验通过；11核心跨安装/RPC ID/镜像/状态/StartedAt不变且healthy，API/Worker/Gateway仍0dede08。两个构建收尾失败及旧核验参数错误保留，未重复已完成构建或真实操作。**仍无本功能永久EF业务/共享保护/Worker/API/Vue或真人登录页面**；同设备历史不计异盘灾备，CI四路成功/前端运行中不冒称全绿。下一步永久业务及真实身份页面/故障矩阵，ACL/删除与其余59项继续。[安装态证据与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_AGENT_RPC.md)。

- **2026-11-02递归所有者RPC/SDK候选2d3b7e0通过，未安装**：独立Plan/Apply/Inspect/Discard、完整请求/方法/单次capability签名、显式HasUid/HasGid（0不等于缺省）、五计数/历史/绑定校验与SDK major1/minor50专属能力协商已接，固定stdin/unit/准确Invocation停止、安装依赖和CI检查已登记。3904 Unit（106专项+4新增EOF）、308 Integration（7默认原生跳过）、434 Linux-root及12 host artifact检查通过，冻结Release零警告错误。新unit有CAP_CHOWN，旧chmod未扩大。**仍无永久业务/Worker/API/Vue或真实签名UDS/HDD验收**，运行0dede08/1.49、两宿主原PID/source及11核心healthy/上一实盘baseline不变，只读预检0，无发布/回滚。下一步宿主正常覆盖与真实四RPC/HDD/拒绝/兼容，再永久业务及真实身份页面；ACL/删除与其余59项继续。[完整候选与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_RPC.md)。

- **2026-11-02递归普通权限0dede08已覆盖，真实身份/目录树/HDD常规页面6场景通过**：唯一发布Invocation f396efd8f67f4c0ca9e02a48315dc9f2成功结束，六组件/HTTP及实际宿主进程同源，生产迁移入库、11核心healthy且8数据库平台不重建。冻结85d7d11验收器以正常Authentik登录完成5成功/1执行前取消，含0变更、显式0000/0777、每场景实盘完整字节/九字段/混合属主/mtime/xattr、5聚合/20子项HDD、6登记/5确认原HTTP重试及刷新、匿名/普通拒绝/CSRF/Origin/退出，独立只读核验准确清理通过，23原主体哈希审计/11唯一Job通过。6真实PNG及320×600取消可见性已核验；同设备元数据保留不计异盘灾备，进行中故障及业务Partial/Unknown仍待。发布源码0dede08的CI五路最终全部成功（41402013851），user NOPASSWD保留，不自动回滚；其余59项/递归所有者/ACL/删除继续，17移出不算完成。[实机证据与边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_REAL_UI.md)。

- **2026-11-02递归普通权限管理员API/Vue候选2056191与验收器f706c86通过，未部署**：已接原树异步预检/明确文件与目录模式/确认/原引用接续取消、Partial/Unknown计数与HDD历史/观测区分及当前管理员处置，原登录/实时权威身份与写入互锁保留。3794 Unit、308 Integration（7默认原生跳过）、832前端Unit、Release零警告错误及类型/构建/lint/格式通过；生产预览44递归+104关联分批通过，148联合首轮147通过/1个null测试断言失败与修复记录保留，不冒称单次148全绿。小屏/桌面动作可见、过期提示和编辑禁用已修，截图/源码/构建摘要核验通过；测试接口/身份/仓储与Agent夹具不是实机业务证据。宿主仍e668dbe/1.49，应用d1fcca8；下一步正常冻结覆盖与真实Authentik→Vue→SQL/Worker→实际目录树/HDD及故障整链，递归所有者/ACL/删除/长期清理和其余59项继续，17项移出不算完成。[候选与边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_WEB_UI.md)。

- **2026-11-02递归普通权限永久SQL/八方保护/专用Worker候选cca8ec9通过，未部署**：真实EF迁移/双Job/Outbox/审计、90秒租约、原请求/计划/执行/回执计数与历史不可改、Partial/Unknown保留保护且不自动Claim、原ID明确处置及旧七方双向数据库/路径/预算保护已接。3794 Unit、259 Integration（7默认原生跳过）、Release零警告错误及10项范围/回执门禁通过；冻结cca8ec9双隔离真实PG全套1执行/1通过/0跳过，独立准确清理、原Unknown锁不改、11核心门禁期间不变且healthy、生产候选表不存在。四轮失败/中断保留，Root/身份/时钟为合成输入；不是实际树/HDD/UI证据。宿主仍e668dbe/1.49，应用仍d1fcca8；下一步接管理员API/Vue、实时身份及真实树/HDD页面与故障整链，递归所有者/ACL/删除/长期清理及其余59项继续，17项移出不算完成。[完整证据与边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_PERSISTENCE.md)。

- **2026-11-02递归内部业务候选71b6334通过，回执丢失保护已覆盖e668dbe**：独立请求/计划/执行HMAC、确认与实时授权、Partial/Unknown保留计数/保护及原ID处置已实现，尚未EF仓储/迁移/八方保护/Worker/API/Vue。3792 Unit（本批114新）、258 Integration（7默认原生跳过）、405 Linux-root及Release零警告错误通过。修复递归及单对象chmod/chown缺失Root时误报Aborted：先查可信HDD/子项，遗留即Unknown，依赖不可用不作缺失。宿主最终e668dbe/1.49正常覆盖；递归4+chmod6+chown6共16个真实签名操作及各自独立HDD/原件/清理通过。递归准确自有回执实际丢失、原件保留、Discard/迟到Apply Unknown且全树/HDD不变与独立核验通过；单对象对应丢失组合仍需安装态验收。应用容器仍d1fcca8、11核心不变且healthy，59项继续，17项移出不算完成。[候选、修复及边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_WORKFLOW.md)。

- **2026-11-02递归普通权限Agent1.49已安装，真实签名RPC通过**：宿主冻结95c0787正常覆盖，真实进程/10.0.13/UDS/权限/HDD/动态入口通过；API/Worker/Gateway仍d1fcca8，11核心容器未重建。原生四RPC在准确HDD树完成4操作（3完成/1执行前取消）、8预检/3执行绑定拒绝，完整2097159字节/原inode/属主/mtime/属性、逐次重放源九字段/Root原件不变、3聚合/12子项HDD与独立准确清理通过。旧单对象权限6操作兼容与独立核验通过，最终任务/终端/锁/屏障与未结束意图预检0、11核心healthy。安装正常重启两宿主，RPC期间PID稳定；未真实人类/永久业务/Worker/API/Vue，仍需完整链、进行中故障、ACL/删除及其余59项，17项移出不算完成。[实机证据及边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_AGENT_RPC.md)。

- **2026-11-02递归普通权限签名RPC/SDK候选aead344通过，未安装**：独立完整请求签名与四RPC、强类型DTO/回执计数、能力1.49协商、固定stdin helper/准确Invocation停止及安装/校验已接，未新增HTTP/Vue入口。3678 Unit（93新专项）、258 Integration通过（7默认原生跳过），33递归/395关联Linux-root零跳过、12宿主artifact/8范围与Release零警告错误通过。复核补SIGTERM逐项取消与Unknown正计数，真实子进程信号后Partial不续做通过；非真实UDS/身份/实盘签名证据。运行仍最后记录d1fcca8/1.48，25281a1内部实盘保持原批次；继续宿主覆盖/原生RPC、永久业务/Worker/API/Vue及真实身份树/HDD全链、ACL/删除和其余59项，17项移出不算完成。[候选与边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_RPC.md)。

- **2026-11-02递归普通权限内部候选25281a1通过真实HDD**：有界乐观清单/独立HDD聚合与子项历史、最深项先执行、逐项永久回执和Partial/Unknown只观察恢复已实现。20专项/382关联Linux-root零跳过、8范围与语法检查通过；冻结独占容器4操作（2完成/1部分/1中止）、2次候选真实SIGKILL、每文件完整2097159字节及原inode/属主/mtime/属性、4份聚合/9份子项HDD和迟到重放不变均通过，独立复核准确清理/11核心不变且healthy。失败与修复保留。未安装/helper/RPC/永久业务/Worker/API/Vue，不算真实身份页面或完整递归权限；运行仍d1fcca8/1.48，继续全链/更多故障、递归所有者/ACL/删除及其余59项，17移出不算完成。[证据与边界](qa/CONTAINER_RECURSIVE_PERMISSIONS_ENGINE.md)。

- **2026-11-02所有者实际变更后取消/Worker回执中断实机通过**：产品保持d1fcca8/1.48，不重部署。精确原helper仍Applying且owner未确认时，原inode已为目标UID/GID、属性/HDD及完整字节符合；真实页面取消与Worker SIGKILL均由原操作恢复Succeeded/Root Completed（退出5.321/0.113秒），不误报未发生或自动恢复。Worker原自然租约保持；迟到Apply重放保持Root/版本/ctime不变。两例及独立SQL/Root/HDD/原件和准确清理通过；8新/16原root边界及宿主检查通过。仍需其余组合、递归/ACL/删除等，59项active。[证据与边界](qa/CONTAINER_OWNERSHIP_POST_CHANGE.md)。

- **2026-11-02所有者d1fcca8已覆盖，真实组撤权/账号停用及正常授权回归通过**：六组件/镜像/HTTP/宿主进程同源，数据库平台未重建。原正快照未过期时，只改本轮临时Authentik身份，产品分别5.221/5.177秒结束helper；原接口拒绝、403/登录实际页面与提示清理、SQL Canceled/Root Aborted、原完整文件/HDD及独立准确清理通过。常规7场景同版本重跑与独立核验通过。首轮截图仅BootScreen已保留并补强后重验；不冒称其他模块即时撤权或全部BFF注销。12新边界/16原观察器通过；继续变更后/回执丢失、递归/ACL/删除和其余59项。[实机证据及边界](qa/CONTAINER_OWNERSHIP_REVOCATION.md)。

- **2026-11-02所有者实时权威身份候选通过，未部署/未实机撤权**：发现6秒巡检原来仍读取2小时快照，新增独立Authentik权威接口与显式DI；所有者预检/执行/恢复校验绕过缓存和claims回退，核对uuid/is_active/真实组，拒绝停用或失联并保留原登录检查。3585 Unit、258 Integration通过（7默认原生跳过），Release零警告错误；新增11个身份Stub边界和4个所有者断言包含在全量中。普通页面快照与其余模块保持，运行仍为最后记录e91a770；继续发布及真实组撤权/账号停用、Root/HDD/页面整链。[实现和验证边界](qa/CONTAINER_OWNERSHIP_LIVE_AUTHORITY.md)。

- **2026-11-02补齐2026-10-31所有者真实故障与小屏修复记录**：d5e62ca实际页面取消/退出、Worker SIGKILL自然租约、Agent重启四例及独立SQL/Root/HDD/原文件核验通过；Unknown不同管理员真实处置、等待目录保护与迟到Apply不重做也通过。目视发现小屏按钮问题后，e91a770已正常覆盖并重验Unknown，确认/取消完整可见，六组件同源、11核心healthy（对应当时检查）、数据库平台未重建。新16/原33+12 root、8范围、类型/构建/lint/格式及32+8分批浏览器通过；两类验收器/夹具失败保留。仍需撤权/变更后等故障、递归/ACL/删除及其余59项；记录补齐不冒称当日重跑。[完整证据与边界](qa/CONTAINER_OWNERSHIP_FAULTS.md)。

- **2026-10-31所有者d5e62ca已覆盖，真实身份/文件/HDD常规页面通过**：六组件/镜像/HTTP与宿主实际进程同源、生产所有者迁移入库；同一次发布208.435秒成功，11核心healthy且数据库平台未重建。正常Authentik登录后7场景（含0:0/无变化/恢复原属主/目录/320×600取消）为6成功1执行前取消，原登记7/原确认6重试与刷新、权限/CSRF/Origin/双端退出通过。SQL/6 Root/6份物理HDD元数据、完整2097159字节/原inode/模式/mtime/子项和准确清理由独立进程复核通过；活动/屏障/租约/临时身份0。验收器Invocation读取与root索引副作用已说明并修复，未重复发布或回滚。所有者进行中故障/Unknown、递归/ACL/删除等仍待，59项active。[实机证据及边界](qa/CONTAINER_OWNERSHIP_REAL_UI.md)。

- **2026-10-31所有者管理员API/Vue候选与小屏取消修复通过，未部署**：显式UID/GID与稳定私有输入错误、原引用预检/确认/取消、当前管理员Unknown处置及身份清理/互锁已接。3581 Unit、247 Integration通过（7默认原生跳过），755前端单元、34所有者生产预览（含320×600明暗取消和原确认不可改写）、89关联浏览器及Release/类型/构建/lint/格式通过。小屏正文内滚动保留底部动作，已复核取消可见；过期提示与原确认不可改写校验也已修正。浏览器为明确测试接口，不冒称真实Authentik/文件/HDD整链。尚未覆盖发布，继续真实身份/实盘与故障验收、递归/ACL/删除及其余59项。[候选、修复与验证边界](qa/CONTAINER_OWNERSHIP_WEB_UI.md)。

- **2026-10-30所有者永久SQL/七方保护与Worker候选通过真实隔离PG，未部署**：ef08f76/ac5c0f3实现独立意图表/EF迁移/永久双Job/Outbox/审计/租约、七方双向发布保护/路径与预算及专用Worker，禁止通用重试/Outbox接管。3581 Unit、214 Integration通过（7默认原生跳过），Release零警告错误；冻结98bdcca真实PG1执行/1通过/0跳过并清理，合成回执不冒称Root。修正旧最新降级断言且独立保留所有旧守卫，原失败记录保留；独立确认11核心不变且healthy、3测试容器和临时库0。管理员API/Vue与真实身份/实盘/HDD页面仍待，运行版本未改。[完整证据及失败](qa/CONTAINER_OWNERSHIP_PERSISTENCE.md)。

- **2026-10-30所有者内部业务编排候选通过，未部署**：独立请求/计划/执行及确认签名、原登录/幂等/期限、取消/租约/Unknown与不重Apply、原inode属主/执行身份/目标UID/GID分离已实现。3579 Unit全部通过（新增101），全方案Release零警告错误；Repository/Gateway为明确内存夹具，不算真实PG/实盘/页面。EF仓储/七方保护/专用Worker注册/API/Vue和真实身份整链继续，运行版本未改。[候选与验证边界](qa/CONTAINER_OWNERSHIP_WORKFLOW.md)。

2026-10-30酒馆C#重构与看板娘已纳入[现有阶段子计划](AI_TAVERN_MASCOT.md)。聊天/配置/媒体编排/动画/余额/睡眠不新增root RPC，不向模型或扩展开放Docker/Agent Socket、任意宿主命令/路径。安装升级、GPU设备和容器生命周期复用既有受控资源流程，模型提出的运维动作仍需原权限/计划/确认/Job门禁；MaintenanceHost在AI服务失败时保持独立可达。此为设计边界，不代表已部署AI能力。

- **2026-10-30 所有者独立引擎与Agent1.48安装态通过，业务/UI待接**：新增显式UID/GID存在位、独立完整请求签名/四RPC、SDK版本能力门禁及单独CAP_CHOWN固定helper；旧chmod未扩权。3478 Unit/213 Integration（7默认原生跳过）、103新增专项、362容器文件Linux-root及Release/探针零警告错误通过。冻结532ceb9实际HDD/NVMe文件/目录20操作、8专属候选强杀、完整2MiB+7/原inode/模式/mtime/子项及20份HDD元数据独立核验准确清理通过；2a9ceb6宿主安装成功，运行exe/DLL映射同源。真实签名UDS6操作5Completed/1Aborted、5份HDD/6 Root与独立精确清理通过，旧权限6 RPC回归通过，11核心不变。Agent/MaintenanceHost为2a9ceb6/1.48，API/Worker/Gateway仍cb4c400；永久意图/七方保护/Worker/API/Vue及真实身份页面仍待，不计完整所有者功能完成。59项active，17项移出不算完成。[实施恢复点与证据](qa/CONTAINER_OWNERSHIP_AGENT_RPC.md)。


- **2026-10-30 普通权限真实页面故障五例通过**：产品仍cb4c400/1.47，无重复部署或回滚。真实页面取消/正常退出、Worker准确SIGKILL与自然租约、Agent实际重启，产品结束helper分别5.457/5.433/0.121/0.024秒；原文件完整2097159字节和九字段指纹不变，SQL双任务/原主体审计/Root Aborted及物理HDD元数据独立核验通过。准确临时容器移除后Unknown保留null/历史/保护；原账号删除，另一管理员320暗色页面先取消再明确处置，原执行Failed、Root仍Unknown，迟到Apply不重做；另一容器目录只在释放保护后创建，唯一新管理员审计通过。独立准确源/CID/身份清理、活动/租约/屏障0、11核心healthy。12新观察器/35权限传输Linux-root与8范围通过；首轮Future等待、Unknown换行帧的验收器失败保留，完整重验通过。所有者/递归/ACL、删除及剩余故障仍待，59项active、17项移出不算完成。[实机故障证据](qa/CONTAINER_PERMISSION_FAULTS.md)。


- **2026-10-30 普通权限cb4c400已覆盖并通过真实页面常规整链**：六组件/镜像/HTTP同源、运行进程映射与权限迁移核对通过。真实Authentik登录后，桌面/320明暗6场景（文件变更/无变化/恢复、目录变更/恢复、Ready取消）、原登记6次/原确认5次HTTP重试、刷新原引用与正常双端退出通过；5 Succeeded/1 Canceled，独立SQL/Root/HDD五份元数据、完整2097159字节/原inode/UID/GID/mtime/子项及准确清理通过。普通8路403/匿名4路401、CSRF/Origin拒绝，活动/屏障/租约/临时身份0、11核心不变。前两轮关闭抽屉选择器、第三轮执行身份与源属主混淆均为验收器失败，原证据保留且准确清理，第四轮完整命令0及独立只读复核通过；产品未回滚。此次重跑3375 Unit/213 Integration（7默认原生跳过）、695前端、35 Linux-root权限/传输、8范围与类型/生产构建通过；GitHub CI仍执行，不签全绿。完整权限和故障矩阵继续，59项active、17项移出不算完成。[发布与真实页面证据](qa/CONTAINER_PERMISSION_REAL_UI.md)。


2026-10-30：**已安装Agent1.47 / c1f3cd7**，新增`whaledeck.agent.v1.ContainerPermissionService`四个独立强类型RPC及`docker.files.permission-intents`。请求摘要与单次capability采用独立permission域，其他/通用授权不能替代。完整原9项identity、父inode/版本、内核FS身份、mode、属性摘要及noChange绑定；回执明确nullable modeConfirmed及HDD历史可能存在/已验证/摘要。真实安装态6操作、5份HDD元数据与独立核验通过；不等于正式SQL/Worker/API/页面权限流程已完成。详见[安装态证据](qa/CONTAINER_PERMISSION_AGENT_RPC.md)。下方历史协议为对应阶段记录。

- **2026-10-30 容器普通权限内部候选通过真实HDD/NVMe**：原inode非递归模式变更、固定HDD元数据快照/独立域、永久原回执与只观察不重做已生成。26新/320关联Linux-root零跳过；冻结996a25c实际两设备文件/目录20操作（16完成4中止，8真实SIGKILL）、完整2MiB+7/原inode/UID/GID/mtime/子项及20份HDD元数据通过，独立只读核验准确清理/11核心不变。首轮卷命名被保护拒绝，修夹具不放宽白名单，失败另证准确清理且不改记通过。未安装/helper/RPC/永久业务/API/Vue，仍a59ec97/minor46；chown/递归/ACL/删除等保留，59项active、17项移出不算完成。[证据与边界](qa/CONTAINER_PERMISSIONS_ENGINE.md)。

- **2026-10-30 目录移动部分源留存Unknown真实页面通过**：实际a59ec97，16份共33554544字节文件的目标已完整发布、1份原件转存/15份仍在源时准确pidfd中断；SQL/Root保留true/null/null与发布保护。原临时身份删除、另一管理员320暗色页面先取消再一次确认，原Job失败/Acknowledged而非移动成功；另一容器写任务仅解除保护后成功。晚到原固定helper Apply仍Unknown，原Root/完整目标及分布两处原件不变；严格准确清理，独立复核活动/屏障/租约/临时身份0、11核心healthy。9新/14原观察器及47移动root回归通过；同HDD、非全部交换/撤权/跨盘验收。59项active、17项移出不算完成。[完整证据](qa/CONTAINER_MOVE_UNKNOWN.md)。

- **2026-10-29 容器移动实际部分文件中断四例通过**：运行a59ec97不重部署；真实BFF明确取消/正常退出、Worker SIGKILL与原自然租约、Agent systemd重启均在已登记部分私有inode时通过，产品结束helper分别4.008/4.041/0.116/0.268秒。完整134218176字节源SHA及9项原指纹不变、目标未发布、SQL/Root三事实false，原任务/回执/审计保留；第三进程独立核对四例与准确清理，活动/屏障/租约/临时身份0、11核心healthy。14项root观察器测试接CI；不冒称可见页面中断、目录树发布/源留存/Unknown或跨盘业务已验。59项active、17项移出不计完成。[证据与边界](qa/CONTAINER_MOVE_INFLIGHT.md)。

- **2026-10-29 a59ec97容器移动真实常规整链通过**：真实Authentik用户名/密码登录，1440/320明暗四次文件/目录移动、四次原登记HTTP重试与刷新原意图、Ready明确取消通过；独立SQL双任务/Root原件、完整2097159字节、混合UID/GID/普通属性与原文件inode匹配。普通8路403/匿名4路401、CSRF/Origin拒绝及双端退出通过。准确测试容器/源和临时身份清理，4 Succeeded/1 Canceled永久历史保留，活动/屏障/租约0、11核心healthy；只读第三进程重核通过。此次实际业务同HDD，不冒称跨盘；进行中取消/撤权/重启/Unknown等仍待，59项active、17项移出不计完成。[实际证据与边界](qa/CONTAINER_MOVE_REAL_UI.md)。

- **2026-10-29 容器移动a59ec97已正常dev覆盖，真实身份整链待验收**：同一发布Invocation的journal成功结束，六组件/镜像/HTTP来源一致；宿主实际可执行文件与DLL映射也为当前安装，新增移动迁移/表已入库。11核心healthy、database-platform未重建，活动移动/屏障/租约0，两个新增GET匿名401；托管容器运行库及PKCS来源分别核验10.0.13。3189 Unit/209 Integration（7默认原生跳过）、冻结实际PG1执行通过及独立清理、655前端和生产预览78/78保持。尚未真实管理员/普通用户、实际业务移动/页面与故障验收；59项active、17项移出不计完成。[发布与边界](qa/CONTAINER_MOVE_DEPLOYMENT.md)。

- **2026-10-29 容器移动永久SQL/Worker/API/Vue候选已生成，尚未覆盖**：迁移与不可变三态事实、Job/Outbox/审计、五方双向发布屏障、专属Worker和禁止通用重试已接通。冻结73fa4dd真实隔离PG1执行/1通过/0跳过及独立准确清理、11核心不变；首三轮测试问题保留并修正。Release零警告错误、3189 Unit/209 Integration通过（7默认原生跳过）；655前端单元及生产预览78/78、类型/构建/lint/格式通过，320明色/1440暗色目视复核。待冻结覆盖与真实身份/实际磁盘/故障整链；宿主仍53701f8/minor46，API/Worker/Gateway仍7b3f44e。59项active、17项移出不算完成。[SQL证据](qa/CONTAINER_MOVE_PERSISTENCE.md)、[页面证据](qa/CONTAINER_MOVE_WEB_UI.md)。

- **2026-10-29 容器移动Agent1.46已安装签收，业务候选继续**：53701f8宿主707文件匹配、签名UDS两类完整移动/取消及复制回归通过；e839a43已安装固定helper三次HDD↔NVMe完整移动/混合所有者与独立Root摘要、准确清理及11核心不变通过。失败观察器现场保留，单备份命名目录属主定点修复。新业务模型/三层签名/调度候选新增96项，全量3187 Unit/205 Integration通过（7默认原生跳过），Release零警告错误；尚未SQL/Worker注册/API/Vue。API/Worker/Gateway仍7b3f44e，59项active、17项移出不计完成。[安装态证据](qa/CONTAINER_MOVE_AGENT_RPC.md)、[业务边界](qa/CONTAINER_MOVE_WORKFLOW.md)。

- **2026-10-29 容器移动minor46候选（尚未安装）**：独立`ContainerMoveService.Plan/Apply/Inspect/Discard`、`docker.files.move-intents`、完整protobuf/消息类型/方法/45秒期限/单次nonce签名及旧版拒绝已接通。Plan有显式OperationKind=Move及文件/目录移动内层oneof；Receipt三项optional bool保留null/false/true，不把Unknown改写成false。固定受限helper、安装源、SDK及原生探针已生成；Release零警告错误，3091 Unit/205 Integration（7原生默认跳过）、399容器Linux-root/12宿主/8范围通过。安装态签名UDS尚待，不算永久业务任务/权限审计或UI完成；59项继续、17项移出不算完成。

- **2026-10-28 容器复制 SQL/Worker/API 候选通过隔离真实 PG**：`e911452` 实现永久意图/EF migration、双 Job/Outbox/审计、共享发布排斥、不可变历史、专用 Worker 与管理员 API。2970 Unit/205 Integration 通过（7 默认原生跳过）；`a6156a0` 冻结真实 PG 1 执行/1 通过/0 跳过，包含并发确认、四方双向触发器、取消/租约/Unknown/保留，独立清理复核及11核心healthy。首轮夹具保留锁导致 Started 断言失败，修正顺序并保留全部新旧保护；未放宽锁。Agent1.45、API/Worker 尚未部署，复制 UI/真实身份与实际文件整链仍待。59 项 active，17项移出不算完成。[证据与失败记录](qa/CONTAINER_COPY_PERSISTENCE.md)。

- **2026-10-28 容器复制 Agent 1.45 候选已接通，未安装**：`6be0751` 新增独立强类型四 RPC、完整请求体签名、版本/能力门禁、SDK 及固定受限 helper/安装源。Release 零警告错误，2882 Unit/201 Integration 通过（7 原生默认跳过），TerminalProbe 编译通过。当前复制 Python 42 项仅 2 通过/40 非 root 跳过；进程 NoNewPrivs=1 阻止 sudo，未覆盖运行服务。前序 CI 四路成功、前端 408/1 的抽屉入场测量已修，开发/生产预览各 18 项通过，新整条 CI 待终态。实际安装态 UDS、永久业务任务/共享屏障/Worker/API/真实 UI 仍待，59 项 active，17项移出不算完成。[证据与边界](qa/CONTAINER_COPY_AGENT_RPC.md)。

- **2026-10-28 容器新建目录已覆盖并通过真实页面常规链路**：实际5f3622d六组件/HTTP同源，更新0/SUCCESS、3分35.989秒，新永久目录迁移入库。真实管理员1440/320明暗共4次中文目录、0750/0700/0755、取消零登记/同HTTP重试原任务/刷新只查/两页完整注销通过；独立SQL/Worker/Root计划指纹、实际空目录inode/1000:1000/权限匹配，普通8路403/匿名401、缺CSRF400/错误Origin403通过。精确测试源/容器/临时身份清理、永久历史保留；4成功、活动/租约/屏障0、11核心healthy。2802 Unit/201 Integration（7默认跳过）、522前端、50联合页面及补充目录10项、冻结真实PG1执行通过并清理。CI40611513488四路success、frontend仍运行。实际业务重启/进行中取消/Unknown跨管理员页面及其他容器写入/隔离/留存仍需继续；59项active，17项移出不算完成。[证据及失败记录](qa/CONTAINER_DIRECTORIES.md)。

2026-10-27 当前安装Agent minor44 / 82850b2：新增独立请求体签名ContainerDirectoryService四方法、固定目录helper/SDK，实际UDS不覆盖创建与永久取消、签名/核心/只读根拒绝及准确资源清理通过。API/Worker/Gateway仍852ca6f；目录业务永久任务/API/UI未接，不签整个目录功能完成。[安装态证据](qa/CONTAINER_DIRECTORIES.md)。

2026-10-27最新安装852ca6f/minor43：精确Docker inspect的受信404新增固定TARGET_MISSING前置条件，SDK映射既有TargetUnavailable，不当作丢失操作回执；线协议字段未变。发布准备故障与真实管理员UI封存/全局保护解除、删除目标10.448秒识别均通过。[证据及兼容边界](qa/CONTAINER_RESTORATION_PUBLICATION.md)。下方为前序批次。

2026-10-27最新实际安装2e13376/minor43：API/Worker在申请发布屏障前重新协商完整属性能力；线协议未变。真实排队重启成功，Root接收64KiB后Worker强制重启和32KiB后Agent重启均明确失败/Discarded、无发布；当前网页4次恢复及六组件/HTTP同源通过。[证据与限制](qa/CONTAINER_RESTORATION_RESTARTS.md)。下方其他“当前版本”为各前序批次。

2026-10-27最新实际安装d8822c6/minor43：普通属性来源使用独立签名restoreSource，持久业务策略/计划和页面勾选已部署，实际BFF→Worker→Agent→Root→HDD/网页4次及默认内容4次通过；旧false MAC/回执兼容，无任意UID/GID入口。ACL/xattr等与更多故障仍待。[实机证据与边界](qa/CONTAINER_RESTORATION_ATTRIBUTES.md)。下方其他“当前版本”为各批次历史。

2026-10-27 当前安装3bac49d/minor42：恢复Worker以既有签名ReadSource→Stage→单次Publish组成持久内容恢复，不扩大Root命令或公开文件字节入口。实际网页两份2097159字节、重启前来源、SQL/Root/HDD/inode全链及双端退出通过；属性/跨路径/重建与故障门禁继续。[证据](qa/CONTAINER_FILE_RESTORATION.md)。

2026-10-27 当前安装 Agent minor42：e6b5034六组件/HTTP来源一致、实际签名 List/ReadSource 与 Root/HDD完整2097159字节、实际独占容器重启后的旧捕获、MAC/重放/核心拒绝已通过。历史来源 RPC 只有内部读取，无公网恢复/发布入口；完整恢复任务继续。[实机证据](qa/CONTAINER_HISTORY_RPC.md)。下方“未安装/两小时观察”为各历史批次的记录。

- **2026-10-27 容器HDD历史校验基础候选**：独立v2容器历史域、字段/游标预算、存在与完整内容校验区分、绑定当前实例的旧捕获只读来源已实现。20新增Linux-root及最终216容器组通过；冻结引擎在真实HDD完整2MiB+7读回/实际独占容器重启后读取旧捕获、错误UUID/旧当前范围拒绝通过，源/沙箱精确清理。尚未安装或接RPC/目录SQL/恢复意图/API/UI，不宣称已恢复文件。运行时fab6e2e+72c72cc helper不变，两小时仍观察；继续独立签名协议与完整恢复链。[证据与剩余](qa/CONTAINER_FILE_HISTORY_ENGINE.md)。

- **2026-10-27 容器历史观察/永久封存候选，未安装**：minor41新增独立签名ObserveRecovery/SealRecovery，历史观察不进原namespace；原journal原子封存并完整保留原件/HDD，冻结minor40 reader与迟到writer也拒绝。2563 Unit/174 Integration通过（7原生夹具跳过）、180容器Linux-root通过；实际固定systemd profile完整2MiB+7、真实停止/重启、历史摘要/封存与当前实例迟到发送拒绝通过，临时资源清理/11核心healthy。没有安装候选或开放恢复SQL/API/UI；59项继续active。[证据与剩余](qa/CONTAINER_UPLOAD_RECOVERY_SEAL.md)。

**2026-10-26 首字节前取消已安装签收**：136b8a0/minor40保存独立Prevented拒收标记；a58a489真实签名UDS先取消/查询/重放，再发送合法首帧，精确CONTAINER_UPLOAD_CANCELED且零暂存载荷。完整2MiB+7发布读回/HDD旧原件仍通过，2441 Unit/160 Integration（6原生夹具跳过）、166容器Linux-root通过；本批载荷精确清理、11核心healthy。永久容器任务/共享写屏障、登录撤销/权限审计及BFF/UI仍待，59项继续。[证据和后续约束](qa/CONTAINER_FILE_CANCEL_FENCE.md)。

**2026-10-26 容器写入Agent已安装签收**：ac72b41/minor39与维护入口已覆盖，真实签名UDS五方法、完整2MiB+7发布/原只读RPC逐字节读回、旧inode/HDD原件、owner/请求体/MAC/重放拒绝与显式暂存取消通过。修复collect卸载竞态掩盖权限拒绝，8故障注入通过；Release零警告错误、2411 Unit/160 Integration通过（6原生夹具跳过）、154容器Linux-root通过。成功与两次失败现场精确核验清理，11核心healthy，应用容器未更新。永久任务/当前权限审计、BFF上传编辑/历史恢复/Unknown及真实UI仍待，59项继续。[完整证据和失败](qa/CONTAINER_FILE_WRITE_RPC.md)。

**2026-10-26 容器写入协议候选（未安装）**：Agent minor39独立五RPC与请求体绑定一次性签名、SDK/Agent/root三层完整流校验、固定受限helper已实现。Release零警告错误、2410 Unit/160 Integration通过（6原生夹具跳过）、138容器Linux-root通过；真实systemd profile完成2MiB+7全内容发布/HDD旧原件、精确InvocationID活任务取消和清理，11核心healthy。没有产品安装态、永久任务/当前权限/审计或BFF写入页面；59项继续active。[证据及边界](qa/CONTAINER_FILE_WRITE_RPC.md)。

2026-10-22 minor38已安装：fd3bda2宿主及独立签名UDS四方法通过，真实完整2097159字节及保护拒绝、systemd沙箱和清理已核对；43项Linux-root通过，最终本机2275 Unit/159 Integration通过（6明确跳过）。API/Worker/Gateway仍9ec8721，业务管理员/审计/BFF/UI未接，不能算完整功能。下方“未部署38”为前序候选历史。[安装态证据](qa/CONTAINER_FILE_READS_INSTALLED.md)。

2026-10-21新增未部署minor38：独立`docker.files.read`及`ContainerFileService` InspectTarget/List/Inspect/Download，严格容器实例/相对路径、各方法签名、完整内容哈希和helper成功EOF后end；原宿主传输profile不变。2263 Unit/159 Integration通过（6原生本机跳过），没有本次安装态或业务/UI验收；实际仍9ec8721/1.37。[候选及未完成边界](qa/CONTAINER_FILE_AGENT_RPC.md)。

2026-10-21 minor37指标连续性已部署：`host.metrics.replay`在现有`HostService.StreamMetrics`中提供单次有界原始批次重放。`replay_recent=true`仅允许`interval_seconds=0`，可选`after_sampled_at_utc`为exclusive原始游标；最多120批/65536点，每批`batch.complete`且RPC正常结束后才交付业务层。Worker独立摄取并在SQL提交后确认游标，不插值、不伪造停机数据。旧单批/持续流兼容；新客户端明确检查major1/minor>=37及独立能力，不静默退回丢点模式。9ba8b9e真实UDS停读20秒补取3批及420秒14序列每条70点/零缺批通过；当前六组件9ec8721来源一致，四历史窗口/80桶SQL比对及匿名/普通权限通过。窄屏和全部下拉交互仍待补验，[证据与边界](qa/TELEMETRY_CONTINUITY.md)。

2026-10-21范围覆盖：按[单工作站59项](SCOPE_SINGLE_WORKSTATION.md)实现，仅本机UDS，不新增远程mTLS节点协议、VM/邮件/DNS托管或插件RPC。既有能力/主版本协商、peer credentials、短时签名、固定helper、资源/路径白名单与核心保护保持；用户/空间授权不能因取消企业租户而省略。下方旧76项与候选版本记录为历史。

2026-10-21新增未部署清理业务材料：独立 Application 校验/签名确认/调度和 Gateway 已接；2124 Unit/146 Integration（6 本机原生跳过）、Release及旧维护快照并发10轮通过，修复候选包含同实例维护读取/发布协调。没有清理 SQL/迁移/Worker 注册/Controller/UI，不冒称永久任务已落库；[材料及失败账本](qa/FILE_TREE_PURGING_BUSINESS_MATERIAL.md)。实际 Agent/维护56101c8/1.36、API/Worker/Gateway2c8d1bb保持，完整76项继续。

2026-10-21实际安装56101c8/minor36：独立清理能力与固定helper通过宿主验证，6c60ea3签名UDS探针/独立磁盘观察器验证两类捕获、三范围、2MiB+7/1GiB+7完整内容、6完成/6取消及精确清理；81精确路径另行确认消失，5私有证据保留。源/归档同HDD，不冒称异盘/安装态强杀或BFF/SQL/人类权限/UI。API/Worker/Gateway仍2c8d1bb；[完整证据](qa/FILE_TREE_PURGING_INSTALLED.md)。清理业务与全部76项继续；以下“未安装minor36”为候选历史。

2026-10-21新增未安装minor36候选：`FileTreePurgingService` Plan/Apply/Inspect/Discard，独立`files.tree-purge-intents`、三范围、严格6/18/12字段、uint64身份和删除事实校验。固定helper/可信loader、精确默认授权升级及测试已接；Release零警告错误、1856 Unit/146 Integration（6本机原生跳过）、冻结Linux清理30/文件184通过。生产仍2c8d1bb/1.35；尚无清理BFF/Worker/SQL/UI或安装态验收。[边界与证据](qa/FILE_TREE_PURGING_AGENT.md)。以下运行版本及候选条目保留各自历史背景。

最新实际2c8d1bb/minor35：新内容证明字段/专用能力已安装并通过同源码签名UDS与完整2MiB+7/1GiB+7独立磁盘、真实身份BFF/Worker/SQL和Overwrite归档实际复用。六组件/HTTP来源及健康独立核对，未增加Agent TCP或绕过原inode树证明。网页交互未签收，[完整边界](qa/FILE_TREE_OVERWRITE_CONTENT_PROOF.md)。下方“1.35未安装”为前序候选，完整76项继续。

2026-10-21未安装修复候选：minor35及`files.tree-overwrite-restore-content-proof`，覆盖计划字段16 `target_content_sha256` 独立于带inode的 `target_tree_sha256`；二者都进入严格计划指纹，Verified目标归档/目录签名改用正确内容域。Gateway新方法要求35和两项能力，不回退旧计划。旧root回执只读可查，不重新执行缺新证明计划。[验证及旧混用问题](qa/FILE_TREE_OVERWRITE_CONTENT_PROOF.md)。实际仍1ea9de6/1.34，完整76项继续。

- **2026-10-20专用覆盖恢复安装态子门禁通过**：57877a9客户端/独立观察器对已装6a6f8e2（1.34）完成签名UDS/固定helper及2MiB+7、1GiB+7完整双原件/新输出/归档manifest校验；新自有夹具与回执精确清理，旧失败现场保留。回收新私有目录按durable retainedIdentity核验，不错误要求沿用原目录inode；原文件与被覆盖目标inode要求保持。5项真实Linux root观察器回归通过。文件源/备份同HDD，不宣称异盘；不包含新BFF/Worker/人类审计/网页或中断交换及Overwrite捕获复用验收。[证据](qa/FILE_TREE_OVERWRITE_RESTORING_UI.md)。下方“未执行/正在运行”为历史，候选业务未部署，完整76项继续。

- **2026-10-20覆盖恢复WebUI候选 f35ee05**：独立3字段登记、当前目录版本冻结、计划/执行双任务、by-key与丢确认只查、取消/Unknown二次确认、覆盖前备份事实及第10类接管提示已接通；历史Trash/Overwrite严格类型均可复用。364前端单元、类型/生产构建/lint/格式通过，主代理Chrome生产预览88/88通过（含320/1045/1440明暗、普通拒绝页就绪后0文件请求）。一次DEV演示身份测试环境不匹配已保留、未削弱断言；[证据与未完成边界](qa/FILE_TREE_OVERWRITE_RESTORING_UI.md)。独立观察器3项真实Linux root范围/清理测试通过，Linux客户端已发布，安装态专用签名UDS/完整磁盘核验正在观察原句柄；未部署候选，真实身份BFF/页面与全76项仍active。实际Agent/MaintenanceHost/Gateway6a6f8e2、API/Worker18f38bb保持；以下为前序历史。

- **2026-10-20覆盖恢复管理员接管/Worker/API候选 d50b765**：第10类现任管理员Inspect/Discard对账、原身份冻结、备份证明单调、原子目录登记/审计/Job/Outbox/锁释放，以及独立HTTP/Worker/取消分流已接通；恢复kind字段扩至32并新增防截断降级保护迁移。Release零警告错误、1738 Unit/146 Integration通过（6本机原生明确跳过）；冻结d50b765工作站隔离真实PG1执行/1通过，临时DB/容器已清理并独立复核、11核心healthy。[证据及未完成边界](qa/FILE_TREE_OVERWRITE_ADMINISTRATOR_RECOVERY.md)。尚未部署：覆盖恢复UI、安装态专用签名UDS/独立磁盘证明、真实身份BFF/页面验收继续；实际Agent/MaintenanceHost/Gateway6a6f8e2、API/Worker18f38bb。完整76项仍active；以下为前序历史。

- **2026-10-20覆盖恢复持久化候选**：SQL仓储、永久双任务/Outbox/共享锁/租约、不可降级的覆盖前备份目录及Trash/Overwrite签名兼容已实现。Release零警告错误、1700 Unit/144 Integration通过（6本机原生跳过）；冻结62cd5dc在工作站隔离真实PG实际1执行/1通过、旧schema升级与审计回滚/取消/Unknown/跨Kind重用通过，临时容器清理独立确认、11核心healthy。前五次夹具/JSON查询失败均保留并修正后完整重验。[证据及未完成边界](qa/FILE_TREE_OVERWRITE_RESTORING_PERSISTENCE.md)。尚未部署：当前管理员对账、Worker/API/UI与安装态UDS/BFF/页面继续；实际Agent/MaintenanceHost/Gateway6a6f8e2，API/Worker18f38bb，完整76项仍active。以下为对应历史。

- **2026-10-20恢复在线后**：11核心healthy、Agent/维护服务重启0、WD live200。Authentik品牌最终验收通过：320/390/740短窗口/1440明暗无横向溢出，修复系统主题切换背景回退及语言控件遮Logo；独立匿名背景全SHA吻合，真实密码/OIDC/双端正常退出与临时身份清理通过。见[最终证据](qa/DISK_CAPACITY_AUTHENTIK_BRANDING.md)。新增覆盖恢复Application绑定/服务/调度与Gateway候选，1678 Unit/143 Integration通过（6本机原生跳过）、183项新纯测试；Windows原子快照并发问题也已修复并回归。尚无覆盖恢复SQL仓储/迁移/Worker/API/UI，未部署候选；见[业务材料边界](qa/FILE_TREE_OVERWRITE_RESTORING_MATERIAL.md)。实际Agent/MaintenanceHost/Gateway仍6a6f8e2，API/Worker18f38bb；完整76项继续active。以下离线/旧候选状态是对应历史。

新增**未安装RPC1.34源码候选**：独立 `FileTreeOverwriteRestoringService` 四方法/专用capability、目标版本/双树证明、覆盖前归档回执、固定helper/可信模块及精确默认根升级。1463 Unit/143 Integration（6本机原生跳过）、27覆盖恢复/驱动与23根升级实际Linux通过；[完整边界](qa/FILE_TREE_OVERWRITE_RESTORING_AGENT.md)。安装态签名UDS、业务永久任务/API/UI及覆盖发布仍缺，实际18f38bb/1.33保持，全部76项继续；以下旧候选/实际版本为历史。

新增未安装 **RPC1.33 源码候选**：独立 `FileTreeRestoringService` Plan/Apply/Inspect/Discard 和 `files.tree-restore-intents`，固定 helper/可信恢复模块与精确默认授权升级已接通。后续66451f7已接Application永久双任务/锁/Worker/事务审计/第九类处置/API，1383 Unit/143 Integration（6本机原生跳过）及冻结实际PG通过；[业务证据](qa/FILE_TREE_RESTORING_BFF.md)。新真实UDS探针已编译但未执行，恢复WebUI/安装态/身份验收与覆盖恢复/清理及全部76项继续。实际e0175a0/RPC1.32不变；[Agent边界](qa/FILE_TREE_RESTORING_AGENT.md)。下方未安装1.32/1.31和业务未接说明为历史。

新增目录回收/HDD恢复仍仅内部源码：独立tree-recycling/restore计划和回执、HDD先验收后逐文件隔离及只观察恢复已通过Linux验证；`files-tree-trash`与`files-tree-restore`只允许被注册表识别，不自动升级默认根或开放CLI/Agent/HTTP。已有目录移动新增父路径/私有目录inode复核候选尚未安装；后续应完成固定源码CI和实际移动链路回归。当前仍adc6cae/RPC1.31，全部76项继续。

2026-10-20实际adc6cae仍为RPC1.31：目录位置恢复已完成覆盖发布/真实身份签收，完整解压的已安装证据见[业务](qa/FILE_TREE_UNPACKING_BFF.md)和[页面](qa/FILE_TREE_UNPACKING_UI.md)。新增HDD目录恢复仅内部引擎源码与隔离Linux验证；`files-tree-restore`仅由内部注册表识别，默认根未升级，没有新protobuf/固定helper/Agent方法/公开HTTP入口。不能把已安装的普通解压RPC冒充目录历史恢复；后续需独立资源授权、任务/审计与新协议签收，全部76项继续。下方未安装记录为前序历史。

新增解压BFF业务源码 e365f4c 尚未安装：持久双任务/共享锁/Worker/当前管理员恢复/API及不可变输入证明已实现，并通过同源码实际隔离PG。独立解压WebUI的281前端单元/127联合浏览器及另1解压接管专项、交互/视觉已验证；真实身份BFF/安装态页面尚未签收。Agent协议仍1.31，不改变下列73513a4安装态证据。详见[业务边界](qa/FILE_TREE_UNPACKING_BFF.md)及[页面](qa/FILE_TREE_UNPACKING_UI.md)。全部76项继续。

最新实际 **73513a4 / RPC1.31** 已签收独立解压Agent子范围：四CI/同源码工作站原生PG及实际签名UDS/helper，PAX/GNU两格式四组合与1GiB+7全量新目录/独立磁盘、nonce/版本/计划/取消及精确清理通过。客户端bc8037d仅validation/docs修正，与产品差异0；不借客户端SHA冒称重建运行时。7类旧文件、OIDC/资产/宿主及11核心健康通过，见[最终账本和首次失败](qa/FILE_TREE_UNPACKING_AGENT.md)。解压业务任务/Worker/API/WebUI仍缺，绑定材料源码已新增但未部署；完整76项继续。下方候选/未安装为历史。

新增 **1.31源码候选，尚未安装**：独立 `FileTreeUnpackingService` 的 Plan/Apply/Inspect/Discard 与 `files.tree-unpack-intents`；完整输入归档/内容证明、格式/登记根/源版本/目标父inode及策略绑定，回执中输入SHA/长度在所有终态保留。固定helper动作与可信模块、只对精确旧默认升级的显式根授权已接通。1196 Unit/137 Integration、153原生树/15根升级通过；6本机PG跳过，真实安装态UDS/BFF/Worker/UI仍缺，不能当作用户已可解压；见[候选边界](qa/FILE_TREE_UNPACKING_AGENT.md)。线上仍abef670/1.30，全部76项继续。下方为对应历史。

最新实际运行时 **abef670 / RPC1.30**：目录压缩WebUI已覆盖并通过真实身份、两格式2MiB+7源/完整原生下载及独立Root/磁盘/成员校验；四CI、工作站冻结PG、六类旧文件与宿主回归通过。协议不变；新的解压RPC/任务/页面仍缺，不把内部codec当作产品入口，见[网页签收及边界](qa/FILE_TREE_PACKING_UI.md)。完整76项继续，下方旧安装态均为对应阶段历史。

当前安装态 **0661051 / RPC1.30**：压缩业务层持久双 Job、共享锁、Worker、人类审计与回执专用 HTTP 已接通，并通过真实身份/已安装UDS/helper、两格式和超过1GiB完整流/独立全SHA验收；四CI与冻结实际PG、六类旧文件/OIDC回归通过。协议不变，普通文件下载仍限1GiB。压缩操作WebUI、解压和目录回收恢复仍缺，完整76项保持active；见[业务后端最终证据](qa/FILE_TREE_PACKING_BFF.md)。下方“BFF/HTTP仍缺/未安装”是历史，不代表当前状态。

最新安装态 **8aa73c0 / RPC1.30**：独立目录压缩与回执绑定大归档下载已通过真实签名UDS/固定helper、两格式2MiB+7及原生TAR超过1GiB完整流/独立磁盘验证，四CI与冻结实际PG、原六类文件BFF/OIDC回归及11核心健康通过。BFF/持久任务/Worker/人类审计/HTTP/压缩WebUI仍缺，不据此签完整目录压缩或76项；见[最终验收](qa/FILE_TREE_PACKING_AGENT.md)。下方“候选/尚未安装”为历史。

新增 **1.30候选，尚未安装**：独立`FileTreePackingService`的Plan/Apply/Inspect/Discard及回执绑定Download，能力`files.tree-pack-intents`/`files.tree-pack-download`。TAR/TAR.GZ格式、源版本/全manifest摘要、双方策略、目标父inode和计划指纹绑定；完整manifest不跨64KiB私有帧。来源要求list/download/archive/tree-pack，目标mutate/upload/archive/tree-pack；只新建目标，不覆盖、不删源。下载仅已完成操作/原owner，重核当前目标策略、原inode/版本/整包摘要，32KiB块、17GiB总上限、600秒/取消和最终完整性核对；不扩大旧1GiB普通下载。下载不占全局写门，只持本操作锁，目标并发变化失败关闭。独立方法capability保持60秒、一次nonce及UDS peer guard，无TCP Agent端口；BFF/Worker的人类权限、持久任务、共享层级锁/审计/API/UI仍待接通。默认根新增files-tree-pack，只精确升级未修改1.29默认并保留`.pre-tree-pack.json`，自定义不扩权。见[候选证据](qa/FILE_TREE_PACKING_AGENT.md)。当前实机仍2a60668/RPC1.29，下方为历史。

最新已安装协议 **1.29 / 5e131e9**：正文搜索已通过同源码CI/实际PG、真实身份API→安装态UDS/helper与管理员网页签收，六组件实际来源和HTTP对应。独立普通用户403、匿名401、CSRF/Origin、完整2MiB+7/原inode及元数据证明、精确清理见[最终证据](qa/FILE_CONTENT_SEARCH.md)。本批仅增加只读正文搜索，不开放任意宿主路径/命令，不签完整文件管理或76项；下方候选/未安装文字为历史。

新增1.29候选（尚未部署）：`FileTransferService.SearchContent`、能力`files.utf8-content-search`，与文件名Search分离。独立请求包含登记根/目录、字面UTF-8关键词、大小写、游标、take及1–16MiB单文件上限；结果为每文件首个匹配行/有界片段、原文件版本、实际读取字节/文件及跳过计数。最多10000项/64MiB/5秒一页、32层、100条、64KiB私有帧；helper另有20秒systemd上限/384MiB内存/单核CPU，不提供任意路径或命令。游标MAC绑定ContentUtf8V1域、根/目录/关键词/大小写/文件上限/祖先版本与10分钟期限。必须同时具备同一登记快照的files-list和files-download；排除保护配置、链接、多硬链接、特殊文件及嵌套挂载，严格UTF-8和全文件版本验证，不把前缀或跳过项当作已查全文。API读前读后复核当前管理员；片段/关键词不写Job、审计正文、日志或URL。完整证据及未验收边界见[正文搜索](qa/FILE_CONTENT_SEARCH.md)。

范围修订：2026-10-13 [P0–P5 基线](GOAL_P0_P5.md) 增加受控终端会话/文件/恢复/网络/网站/邮件/DNS/多节点适配。源码1.17通知私有配置、1.18宿主PTY基础，保留本地UDS限制，不得直接放宽成任意路径/可执行程序RPC；新增能力须独立设计、能力协商和安全测试。P5远程Agent采用专用mTLS通道，本地UDS不暴露TCP；远程写入须同时验证节点/资源/主体/短时capability。

本文定义 `WhaleDeck.Api/Worker` 与宿主机 `WhaleDeck.Agent` 的内部契约。Agent 是唯一可以访问 Docker Engine、systemd、journald 和批准宿主机资源的组件。

开发空间拟新增专用 `RPC-DEV-001..007`，只处理登记空间/环境/run/session ID，按能力协商启用。代码执行和调试发生在隔离空间内，不新增任意宿主命令/路径接口；调试适配器与 IDE 不持有 Docker/Agent Socket。契约与数据流见 [开发空间 Agent 契约](DEVELOPMENT_WORKSPACES.md#6-agentworker-契约)。此处是待实现设计，**源码协议 1.25 尚未包含开发空间能力**，登记开发文件根不代表空间运行时已实现。

## 1. 传输与版本

最新运行时 **1399563/Agent1.28** 移动WebUI及真实身份/安装态链路已经签收，见[最终证据](qa/FILE_TREE_MOVE_UI.md)。协议仍1.28。下方“WebUI仅本地/未安装”为对应历史，不覆盖本记录；完整文件管理与原登录丢失后的当前管理员处置仍待继续。

最新上层运行时 **39cb274/Agent1.28**：移动异步BFF/永久双任务/共享锁/Worker与人类审计已通过实际身份/SQL/安装态UDS验收，见[后端证据](qa/FILE_TREE_MOVE_BFF.md)。移动WebUI仅本地候选，未生产签收；协议仍1.28，不把下方历史“尚未接通/未安装”当作当前状态。

**最新已安装1.28 / 4fd9ba7**：独立移动RPC/固定helper/显式根策略/旧默认备份，以及真实UDS的2MiB+7、1GiB+7、完整字节/原inode保留/取消栅栏/清理已通过。源码四CI、冻结实际PG、真实更新unit终态/安装SHA/权限见[安装态签收](qa/FILE_TREE_MOVE_AGENT.md)。移动BFF/Worker/UI仍未接通；下方“候选/1.27”为历史，不代表当前Agent。

2026-10-18候选协议**1.28，尚未安装**：新增独立`FileTreeMoveService.Plan/Apply/Inspect/Discard`与`files.tree-move-intents`。固定helper枚举`tree-move-*`及源/目标显式`files-tree-move`根授权；复制域不授予移动权限。只传既有copy摘要+源父UInt64身份+外层fingerprint，不传完整清单/任意路径/UID；回执新增`destinationPublished/sourceRemoved/sourceRetained/partialRetained`，未知结果不重新Apply。旧默认根策略精确升级，自定义保持；验证和边界见[Agent候选证据](qa/FILE_TREE_MOVE_AGENT.md)。BFF/Worker/UI尚未实现，以下1.27仍是当前线上。

最新上层运行时 **6c5b1d6/Agent1.27**：独立目录复制异步BFF/双任务/共享锁owner/Worker与WebUI已实机签收；原登录计划、刷新只读恢复、暂态Unknown保锁/不重新Apply及真实管理员/普通用户链路见[最终证据](qa/FILE_TREE_COPY_UI.md)。协议版本不变；下方“候选/未接通”为当时历史状态，不代表当前运行时。

新增上层候选（尚未发布，不变更Agent1.27协议）：目录复制采用异步BFF计划/永久双任务/确认/Worker，不在HTTP请求中等待扫描；原登录绑定登记键只通过GET恢复。Root开始后若传输失败，BFF持久Unknown并保留共享路径锁，后续只Inspect/Discard原执行ID，禁止重新Apply。源码2ece1c1及后续WebUI证据见[目录操作](DIRECTORY_TREE_OPERATIONS.md)和[页面验收边界](qa/FILE_TREE_COPY_UI.md)；运行时仍以下方e0efb8e为准。

**已安装1.27，运行时e0efb8e**：独立`FileTreeCopyService.Plan/Apply/Inspect/Discard`和`files.tree-copy-intents`能力。只传登记源/目标、原版本、有界计划摘要/父目录UInt64身份与回执，不传16MiB完整清单或任意宿主路径/UID/命令；旧普通文件计划与签名JSON不变。新增固定tree-copy枚举与独立`files-tree-copy`根授权，仅精确旧默认配置自动升级，自定义/收紧策略保持；新树操作独立16GiB/384MiB/128FD/1CPU预算，不放宽旧1GiB上传。2MiB+7与1GiB+7的安装态SDK/UDS/helper复制、完整字节/元数据/回执、方法与nonce、owner/版本/取消栅栏及清理实际通过。BFF异步计划、持久目录任务与人类审计/UI尚未接通，不能在HTTP请求内直接等待整树散列。见[安装态验收和失败记录](qa/FILE_TREE_COPY_AGENT.md)，全部76项继续。

2026-10-17最新运行时6dd60dd/Agent1.26：FileArchiveService已安装，普通文件历史/回收恢复及共享层级锁已通过实机链路；下方“1.26尚未安装”为历史。目录完整清单/复制内部引擎尚未安装或注册独立RPC，开发空间仍未实现，不可从现有FileRoot推断新能力。见[最新签收](qa/FILE_HIERARCHY_LOCKS.md)。

源码扩展1.26（尚未安装）：专用`FileArchiveService.List/Plan/Apply/Inspect/Discard`，能力`files.archive-intents`；与旧上传/变更wire和永久签名JSON分离。固定helper仅增加archive-list/plan/apply/status/discard枚举，模块root所有/单链接/不可组或其他用户写；历史页50返回/500扫描/有界JSON，Exact UInt64身份/纳秒/完整SHA和HDD证明逐层验证。只接受登记根、相对路径和版本/操作UUID，不接受HDD绝对路径、任意UID或命令。新目录权仅对精确原始/1.25默认注册表升级，任何自定义/收紧策略保持。源码及实际证据见[文件历史与回收站](FILE_HISTORY_RECYCLE.md)，不能将协议/SQL测试当作安装态或UI通过。

2026-10-17实际运行时931a24c/Agent1.25已经签收UTF-8预览编辑、版本冻结确认保存及覆盖统一完整HDD前置备份，见[最终证据](qa/FILE_TEXT_HDD.md#最终运行时签收931a24c--agent125)。原文件变更及1.24有界目录树/名称搜索保持，下面旧未部署说明为历史；目录树/搜索仍依赖files-list授权，不扩大到任意路径或正文搜索。历史管理/恢复、开发空间、目录复制移动及完整文件管理仍待继续。

- 协议：gRPC，包名 `whaledeck.agent.v1`。
- 传输：Unix Domain Socket `/run/whaledeck/agent.sock`，不监听 TCP。
- Socket：`whaledeck-agent:whaledeck`、`0660`，由非 root 的 Agent 服务创建；仅 Agent 与 API/Worker 的专用宿主机组可以连接。能力密钥与注册表仍由 root 所有且 Agent 只读。
- Agent 使用 Unix peer credentials 校验调用进程，并验证短时签名能力声明。
- `GetCapabilities` 返回 Agent 版本、协议版本和方法能力；未知主版本直接拒绝，次版本按能力协商。
- 浏览器不得连接 Agent。宿主机稳定入口只读取 Agent 原子写入的脱敏维护快照。
- 当前源码协议版本为 `1.25`，新增 `files.hdd-versions`（源码实现，部署证据见下方专项账本）；`1.24` 为 `files.bounded-browser` 与目录树/名称搜索；`1.23` 增加 `files.mutation-tombstones` 与独立 Discard 方法；`1.22` 新增 `files.registered-mutations`；`1.21` 为 `files.staged-publication`，`1.20` 为 `files.registered-streams`，`1.19` 为 `docker.terminal.exec`，`1.18` 为 `host.terminal.pty`，`1.17` 为 `notifications.private-configuration`。历史 `1.4` 增加普通 Docker 网络与孤立卷管理，`1.5` 增加有界 Docker 事件缓冲与时间线能力 `docker.events`，`1.6` 将数据库、备份、Compose、主机与平台维护预检分流到 `ManagedResourceService.PlanAction`，`1.7` 增加只读进程能力 `host.processes`，`1.8` 扩展容器摘要（`docker.container-summary`），`1.9` 增加 `host.disk-io`，`1.10` 增加 `docker.usage`，`1.11` 增加兼容只读字段 `docker.relationships`，`1.12` 增加 `applications.configuration`，`1.13` 增加 `applications.backups`，`1.14` 增加 `applications.backup-retention`，`1.15` 增加 `backups.capacity`，`1.16` 增加 `host.load-average`；旧次版本按能力协商并安全降级。

### 覆盖前完整 HDD 旧版本（1.25）

`FileUploadReceipt.hdd_backup` 为可选强类型 `FileHddBackupProof`：操作 UUID、批准存储 ID、旧源版本、大小、完整 SHA256、UTC 毫秒和是否不同设备。新建文件没有前序证明；覆盖必须有原操作及原源版本对应证明。`result_code` 只允许有界 `FILES_BACKUP_*` 安全错误码，不透传路径/正文或原始异常。

API/Worker 的暂存与发布写入口要求 `files.hdd-versions`，旧 Agent 不静默降级。直接上传与暂存发布在同一 namespace 锁内、原子交换前，共用已钉住物理 HDD 身份/空间/权限的 root 模块。完整复制、fsync、SHA256复读与私有回执均先于发布；失败保持源内容，不确定结果只观察恢复。Worker 每6秒续原90秒租约及检查取消/身份/期限，发布最多10分钟；丢租约/撤权/取消/故障停止同一 invocation，已提交不撤销。见[实现与验收状态](qa/FILE_TEXT_HDD.md)；此能力不包含历史列表/恢复/自动清理或容器文件。

### 登记文件变更（1.22）

独立`FileOperationService.Plan/Apply/Inspect`，每方法capability、UDS peer与nonce继续生效。强类型枚举仅CreateDirectory/CopyFile/MoveFile/SetPermissions；不能传命令、UID、宿主绝对路径或任意JSON脚本。计划以uint64设备/inode和有符号纳秒精确表达原对象/父目录身份、原版本、大小/完整SHA、普通权限及opaque fingerprint；Apply绑定永久UUID、不可逆owner与同一计划，回执再核对UUID/操作类型/指纹/大小/SHA。

1.23增加`Discard(FileOperationApplyRequest)`和`files.mutation-tombstones`能力；仅此方法的签名可调用固定`operation-discard`动作。新记录只写原owner/UUID/计划绑定的Aborted回执，不需要源路径仍可读；迟到Apply只重放Aborted，不执行。已有Completed不回滚，已有非终态只观察恢复，Unknown不重做。新BFF要求此能力，不能对1.22旧Agent静默绕过取消保护；源码实现不等于安装态已签收，见[工作流账本](qa/FILE_MUTATION_WORKFLOW.md)。

固定helper现有operation-plan/operation-apply/operation-status/operation-discard四枚举；相邻执行模块须root所有、单链接、不可组/他人写。上传和变更共用非阻塞namespace提交锁，忙时不误标Unknown；新注册根须明确files-mutate。安装只升级与旧默认完全相等的注册表并原子备份，任何自定义/收紧规则原样保留。新BFF/持久任务/Worker/人类审计/UI在3e2da89源码中已通过门禁，尚未覆盖该运行时；最后安装态仍3f47300/1.22。见[文件变更](FILE_MUTATIONS.md)及[源码验收](qa/FILE_MUTATION_WORKFLOW.md)，不代表完整文件管理。

### 登记文件传输（1.20；1.21增加暂存发布）

专用 `FileTransferService.ListRoots/List/Inspect/Download/Upload/GetUploadStatus`；根ID与相对路径、版本化顺序流、32KiB帧、1GiB与时间/并发/容量预算、root-only回执和Unknown禁止自动重写。独立root配置升级保留，`openat2`目录FD禁止链接和根以下跨挂载；原子EXCHANGE保留旧对象。1.21增加方法级capability的`StageUpload/PublishUpload/DiscardUpload`：先完整收取校验并持久Staged，再由持久Worker复核权限/期限/取消/租约后发布；取消先创建root tombstone阻止迟到发送，Completed不可撤销，Unknown不自动重写。浏览器只经15378ec已验收的BFF/确认/持久任务/人类审计与WebUI，不直接调用RPC；基础见 [文件通道](FILE_TRANSPORT.md)，当前闭环和剩余项见 [实机证据](qa/FILE_MANAGEMENT.md)。

### 宿主PTY（1.18）

源码为**1.25**；1.19已增加专用 `ContainerTerminalService.Inspect/Connect` 和 `docker.terminal.exec`。新文件能力部署状态见文件通道与BFF记录，下方1.18为宿主能力加入时的历史版本，仍保持兼容。

独立 `HostTerminalService/Connect` 双向流同时验证UDS peer与方法绑定、单次nonce的短时capability；首帧只接受canonical UUID、主体、open与2–400列/行。后续仅4KiB内的二进制input、resize、close，不可更换目标、主体、UID、路径或启动程序。root与Agent注册表共同批准固定宿主资源，helper在独立systemd cgroup里以固定非特权身份启动，管道正文不进入操作存储/日志。退出/断线/超时清理，防重放元数据由root原子维护，停止必须匹配systemd InvocationID。原生证据见 [PTY基础](qa/HOST_TERMINAL_PTY.md)。

浏览器只连接BFF的一次性、登录绑定WebSocket，不直接连接本RPC；BFF持久元数据与审计见 [会话层与实际状态](qa/HOST_TERMINAL_BFF.md)。当前宿主会话仅管理员共享的受限身份，不是root控制台、租户级文件系统隔离或开发空间终端；085acef容器BFF/UI已覆盖部署并通过真实链路/浏览器验证，见 [当前证据](qa/CONTAINER_TERMINAL_BFF_UI.md)。文件传输等仍缺，不能签完整P1-11。

### 容器Exec（1.19）

Inspect只接受`ResourceReference(type=Container, id=完整小写64位ID)`，返回名称、镜像、本次启动实例与配置用户，不含Env。Connect首帧`ContainerTerminalFrame`将既有有界终端payload和容器ID/启动实例/sh|bash|ash绑定；后续帧不得更换目标、实例或shell。独立方法capability、UDS peer与单次nonce继续生效。

Agent与root驱动分别检查核心保护及隔离；root驱动通过固定Docker Unix API建立真实Exec，等待实际PID再Ready，保留容器配置的用户/隔离。pidfd只关闭本次交互Exec，不停止容器；主动脱离终端的后台服务归容器管理，不承诺宿主PTY的全cgroup清理语义。标准输入与输出都受预算限制，root回执不存正文或凭据，停止必须匹配InvocationID。实现、失败与实际验证见 [容器Agent证据](qa/CONTAINER_TERMINAL_AGENT.md)。浏览器仅通过085acef已签收的专用BFF许可/持久模型/审计和WebUI访问，不直接连接本协议；文件传输/隔离/清理仍待继续。

### 通知私有配置（1.17）

`notifications.private-configuration` 增加独立 `NotificationConfigurationService/Inspect/Apply`。Inspect 接受渠道 UUID 和可选操作 UUID，只返回别名/布尔/不透明版本及原操作回执；`binding_current=false` 表示已被后续变化取代。Apply 的私有字节只经 UDS 和 helper stdin，在有界校验后送固定 root writer，不能进入 OperationStore/任务/审计或命令参数。根回执和绑定同一个原子文件提交，可在输入暂存过期后查询确认；最终 Application 永久幂等和 PG 一致性仍须实现。

固定 helper 用短时 systemd unit 逃离 Agent 只读挂载命名空间，writer 自身保持 ProtectSystem=strict，只有通知私有目录可写、无网络 socket；不扩大 Agent 的 ReadWritePaths。详见 [实现与验收状态](qa/NOTIFICATION_PRIVATE_CONFIGURATION.md)。源码与已部署运行时须按该证据区分；其他原有 1.16 能力保持兼容。

### 主机负载与状态（1.16）

现有 `HostService.StreamMetrics` 有界批次增加 `load.average.1/5/15`（tasks）和 `load.normalized`（percent）；后者是一分钟负载除以逻辑核心数，不是 CPU 使用率，允许超过 100%。缺失/非法 `/proc/loadavg` 返回 Unavailable 质量。沿用 6 秒采样、UDS/短时 capability、14 天指标保留；不新增宿主路径、命令或 TCP 方法。

`ListSystemdUnits` 仍仅注册单元；状态按 `ActiveState/SubState/LoadState/UnitFileState` 命名属性读取，不依赖输出次序。现有 Docker 原生 summary `Status` 与进程 State 共同用于健康判定；starting/未知/失联不能解除风险，未配置健康检查不等于健康检查通过。详见 [状态与负载验收](qa/HEALTH_ALERTS.md)。

### 备份目标容量（1.15）

`ManagedResourceService.GetBackupTargetCapacity(Empty)` 仅返回批准 HDD 目标的 logical ID、可用标志、总/已用/可用字节、采样 UTC 时间及稳定错误码，不接受任意路径。Unix peer credentials 与绑定方法的签名 capability 仍生效。固定 root helper 无参数只读查询，验证目录无 symlink、与 HDD 基目录同文件系统；Agent 缓存 30 秒以限制 sudo 日志，客户端拒绝超过 90 秒或非法容量样本。

Worker 按策略创建只读 `BackupStorageCapacity` 规则，告警去重、升级、静默到期及恢复写现有表。未知容量不能恢复或降低已有临界风险，低于 256 MiB 空闲触发临界；禁用策略可显式收尾告警。该规则不能由通用告警编辑入口覆盖。存储模型不变，本阶段无新 migration；真实隔离库仍通过完整 migration 验证。

### 应用归档保留（1.14）

`applications/cleanup-backups` 使用既有计划/执行 RPC，参数仅允许 slug、retentionDays（1–3650）和 retentionCount（1–365），计划绑定 root 所有的已校验归档集合。清理不会改变应用运行数据，始终保留最新一份；普通停止/删除保护不能通过清理入口绕过。清理也使用 API job UUID 对应的独立 systemd 单元，删除每对归档/元数据之前先持久化 intent；恢复仅收尾已经开始的一对，不擅自继续其余候选。终态结果携带真正删除的 backup ID，Worker 在成功、失败或取消时按原资源更新 Expired 历史，不删除审计记录。

应用策略强制 gzip/SHA256，启用需管理员确认，并持久化 live/quiesced 一致性。Worker 调度及备份完成后分别安排有幂等键的清理；签发前检查策略仍启用且版本一致，并生成新计划，不复用排队前的过期计划。

### 应用归档（1.13）

`applications/backup` 与 `applications/verify-backup` 使用既有 `ManagedResourceService.PlanAction/RunCompose`、短时 capability、确认、资源锁和单次计划。范围固定为批准的普通应用配置、data bind 与独占本地卷，禁止核心与共享资源；预检使用私有 HMAC，不返回 Secret 值或其公开散列。默认 quiesced 仅提供文件系统暂停，不保证数据库事务一致性；不提供恢复或下载。

备份由 UUID 绑定的独立、限时 systemd 服务执行。应用备份/校验的 Agent operation ID 固定等于 API job ID，Worker 在发送 RPC 前持久化它，防止响应丢失或并发取消保存冲突造成“尚未执行”的误判。Agent 保存恢复标记，重启后只观察原服务，不重启或复制任务。取消须等待原服务停止且暂停成员恢复；已完成归档可优先于迟到的取消。ExecStopPost 与定时恢复使用项目 flock，不能干扰存活备份。Worker 将归档结果写入 BackupRecord，校验任务只更新原记录的校验状态，不写应用更新历史。

### 应用参数编辑（1.12）

当前实现增加 `applications.configuration` 能力与 `ManagedResourceService.GetApplicationConfiguration`。快照只返回结构化资源、现有环境变量名称及命令覆盖存在标记，不返回环境值、Cmd 或 Entrypoint 原文。

`applications/configure` 预检由 API 所有者绑定短时票据提供候选；计划绑定源文件、服务成员、候选内容、已缓存镜像与批准网络。执行消费一次票据并再次核对指纹。仅保存不重启；保存并重部署禁止隐式 build/pull，数据卷不自动清理。核心资源、任意宿主路径与受保护网络不能通过此入口修改。配置预检使用清空继承环境后的固定 CLI 环境，文件权限 `0600`。

### 容器资源关联（1.11）

既有 `InspectContainer` 增加可选 `relationships`，包含实际 image ID、Compose project/service、network mode、结构化网络端点、挂载与端口映射。网络最多 128，挂载/端口各最多 256，单字符串最多 4096 字符，所有文本合计最多 262144 字符；超限标记 `is_truncated`。只投影固定字段，不返回 Env 值、driver options 或原始 Config。宿主机映射配置不代表正在监听；运行时已解析端口优先，停止容器可退回配置值，未指定 host port 展示自动分配。

容器摘要同时增加实际 image ID、named volume names、network IDs，供关联资源页精确反向筛选，无逐容器 inspect N+1 请求。旧 Agent 的可选消息为空，UI 明确提示不能伪造“没有关联”。Compose labels 仅供导航，不能赋予管理权；只有注册表认可的 ComposeApplication 才显示应用详情，保护规则仍由注册表与标签双重执行。

### 容器资源采样（1.10）

`DockerService.GetContainerUsage(Empty)` 返回 `ContainerUsageBatch`，只读缓存，不触发 Engine 采样。Agent 每 6 秒通过 Docker Engine `stream=false&one-shot=true` 采样；每轮总预算 5 秒、最多 8 个并发请求、最多 256 个容器，并返回总数、截断及跳过计数。超过 18 秒未更新标记 stale，前端同时检查每个容器自身时间戳。

CPU 用相邻原生计数器差值计算，100% 代表一个逻辑核心（可超过 100%）。首次、重启、计数器重置、无效或超长窗口返回 Warmup/null。内存扣除 cgroup 可回收文件缓存；缺失字段保持 null。停止容器返回 Stopped/null，读取失败返回 Unavailable/null。网络与块 I/O 是累计字节而非速率。RPC 不推进计数器基线，不启动逐用户/逐页面 Docker 统计流。

Worker 将同一缓存批次的 CPU、内存、累计网络/块 I/O 和 PID 指标批量写入现有指标存储；按资源、设备、类型和 PostgreSQL 微秒时间戳去重，权限仍限管理员。没有成功逐样本 Info 日志。

## 2. 通用消息

### 2.1 请求上下文

所有非健康检查 RPC 必须包含：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `request_id` | UUID | 每次调用唯一，用于日志关联 |
| `trace_id` | string | 贯穿 HTTP、任务、RPC 和审计 |
| `actor_subject` | string | Authentik Subject；系统任务使用固定系统主体 |
| `job_id` | UUID? | 异步任务 ID |
| `idempotency_key` | string? | 写操作必填，同动作/资源重复提交返回原结果 |
| `issued_at_utc` | timestamp | 签发时间 |
| `expires_at_utc` | timestamp | 最长 60 秒，过期拒绝 |
| `capability` | bytes | 签名后的动作、资源和权限声明 |

能力声明至少约束 `action`、`resource_id`、`job_id` 和有效期。Agent 不根据前端传来的角色字符串自行推断权限。

### 2.2 资源引用

```text
ResourceRef {
  resource_type
  resource_id
  expected_version?
}
```

`resource_id` 必须来自 Agent 的资源注册表。涉及宿主机路径时，API 只发送资源 ID 或挂载 ID，Agent 从本地只读注册表解析实际路径；不得接收任意绝对路径。

### 2.3 异步操作

写 RPC 返回：

```text
OperationRef {
  operation_id
  job_id
  state
  phase
  progress_percent?
  accepted_at_utc
}
```

状态为 `Queued`、`Running`、`WaitingForHealth`、`Succeeded`、`Failed`、`RollingBack`、`RolledBack` 或 `Canceled`。Agent 在 `/var/lib/whaledeck-agent/operations` 原子保存操作状态和非敏感恢复数据；Docker、API、PostgreSQL 或 Valkey 重启不能丢失操作。

### 2.4 错误码

| 代码 | 含义 |
| --- | --- |
| `INVALID_ARGUMENT` | 字段、枚举、资源组合或计划哈希无效 |
| `PERMISSION_DENIED` | 能力声明无权执行该动作 |
| `RESOURCE_PROTECTED` | 目标为受保护资源，普通流程禁止操作 |
| `RESOURCE_CONFLICT` | 资源锁、端口、名称、挂载或并发操作冲突 |
| `PRECONDITION_FAILED` | 健康、磁盘空间、版本或计划哈希不满足 |
| `NOT_FOUND` | 已批准资源不存在；不返回额外路径信息 |
| `UNAVAILABLE` | Docker/systemd/依赖服务暂不可用 |
| `OPERATION_NOT_CANCELABLE` | 当前阶段不能安全取消 |
| `ROLLBACK_FAILED` | 原操作和回滚均失败，需要人工介入 |

Agent 错误只返回安全摘要和诊断 ID，不返回完整环境变量、命令行、Secret 或配置文件内容。

## 3. Agent 与操作状态

| RPC ID | Service/Method | 类型 | 调用方 | 说明 |
| --- | --- | --- | --- | --- |
| `RPC-AGT-001` | `AgentService.GetCapabilities` | Unary | API/Worker | 版本、协议、平台和支持能力 |
| `RPC-AGT-002` | `AgentService.GetHealth` | Unary | API/Worker | Agent、Docker、systemd 和本地存储状态 |
| `RPC-AGT-003` | `AgentService.WatchHealth` | Server stream | Worker | 心跳和能力变化，低频发送 |
| `RPC-OPS-001` | `OperationService.GetOperation` | Unary | API/Worker | 查询持久操作状态 |
| `RPC-OPS-002` | `OperationService.GetMaintenanceStatus` | Unary | API | Docker/主机/自身维护阶段和结果 |
| `RPC-OPS-003` | `OperationService.CancelOperation` | Unary | API | 在声明为可取消的安全阶段取消 |
| `RPC-OPS-004` | `OperationService.WatchOperation` | Server stream | API/Worker | 任务阶段变化；断线后可按游标恢复 |

Agent 每次维护状态变化都原子写入 `/run/whaledeck/maintenance/status.json`。该文件只包含状态、阶段、时间和安全错误码，由宿主机稳定入口提供给维护加载页。

## 4. 主机、设备与指标

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-HOST-001` | `HostService.GetHostInfo` | Unary | 主机名、发行版、内核、架构、启动时间、CPU/内存摘要 |
| `RPC-HOST-002` | `HostService.StreamMetrics` | Server stream | 每 6 秒发送 CPU、内存、负载、网络和磁盘 I/O 采样 |
| `RPC-HOST-003` | `HostService.ListNetworkInterfaces` | Unary | 网卡、地址、链路、速率、路由摘要和累计流量 |
| `RPC-HOST-004` | `HostService.ListStorageDevices` | Unary | 磁盘、分区、文件系统、挂载、inode 和 SMART 摘要 |
| `RPC-HOST-005` | `HostService.RebootHost` | Operation | 管理员确认后重启；拒绝关机请求 |
| `RPC-HOST-006` | `HostService.ListProcesses` | Unary | 有界进程快照、CPU/内存/PID/名称排序、过滤及分页 |
| `RPC-HOST-007` | `HostService.GetProcess` | Unary | 通过 PID 与启动身份读取当前只读详情；PID 复用返回不存在 |

进程采样每 6 秒一次，不记录成功采样日志。CPU 根据单调时间和累计 CPU 时间差分，100% 为一个逻辑核心；首次采样或新进程返回 `null`，不伪造 0%。返回采样时间、窗口、18 秒过期标记、截断标记与跳过数量；采样上限 32768，每页 1–500，过滤最长 128。只返回 PID、父 PID、UID、名称、状态、线程、启动时间和 CPU/内存统计，不读取或返回 argv、环境变量及可执行路径。详情的 `instance_id` 为 `pid:启动时间UTC ticks`，不能用新进程替代已退出实例。API 在未知主版本或未声明能力时返回 503 `AGENT_CAPABILITY_UNSUPPORTED`，不降级为伪空列表。

名称与内存直接来自固定 status 字段，不使用会间接读取 cmdline 的框架名称/进程信息补全路径。名称为内核 `Name`，可能按内核规则截短；内存按 kB 转字节，内核线程缺失地址空间字段时为 0，格式错误或整数溢出时跳过而非伪造值。

指标使用单调计数器计算速率，包含采样起止时间和设备稳定 ID。Worker 负责聚合、降采样和 14 天清理，Agent 不为每次采样写 Info 日志。

`1.9` 的主机指标后台采样器独立于 RPC 查询：同一批次共享采样时间，多个页面/API/Worker 读取不会推进计数器基线。首次采样、计数器重置返回 `Warmup`；磁盘无完成 I/O 时延迟返回 `Idle`，API 将非 `Good` 值投影为 `null`，不把缺失或空闲画成零延迟。仅汇总实际块设备，不重复计算分区、device-mapper 和虚拟磁盘。

新增 `disk.read.iops`、`disk.write.iops`（operationsPerSecond）及 `disk.read.latency`、`disk.write.latency`（milliseconds）。磁盘速率按 sector 差值 × 512 / 单调时间差；延迟按读/写累计毫秒差 / 完成 I/O 数差，表示内核请求完成耗时而非磁盘设备自身纯服务耗时。历史延迟按匹配 IOPS 加权。字段依据 [Linux I/O statistics](https://docs.kernel.org/admin-guide/iostats.html)。

`GET /api/v1/metrics` 的 `window=live|1h|24h|7d` 为管理员只读接口；历史分别按 30/300/1800 秒聚合，返回 121/289/337 个对齐时间桶和 `windowStartUtc/windowEndUtc/resolutionSeconds`，当前桶可能未结束。无采样桶为 `Missing/null`。实时保持最多 600 个原始点的旧 `take` 兼容范围；Vue 使用固定 6 分钟 61 槽。数据库端有界聚合，不把 7 天原始样本全部加载到 API 内存。UTC 日分区及按分区 14 天保留已有专用 migration/SQL 与历史验收；分钟/小时与迟到回填见 [聚合证据](qa/METRIC_AGGREGATION.md)，不能把此子项已验证当作整个监控或 P0–P5 已完成。

## 5. systemd、日志与系统更新

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-SVC-001` | `SystemdService.ListUnits` | Unary | 白名单范围内 unit 状态和启动方式 |
| `RPC-SVC-002` | `SystemdService.ChangeUnitState` | Operation | 启动、停止、重启白名单 unit；核心 unit 使用专用流程 |
| `RPC-SVC-003` | `SystemdService.ListTimers` | Unary | WhaleDeck 注册 timer、上次/下次运行和结果 |
| `RPC-LOG-001` | `JournalService.Query` | Unary | 按 unit、级别、时间和游标查询，限制行数/响应大小 |
| `RPC-LOG-002` | `JournalService.Follow` | Server stream | 受限实时日志；断线和慢消费者主动结束 |
| `RPC-UPD-001` | `UpdateService.Check` | Operation | 检查可用普通系统更新和待重启状态 |
| `RPC-UPD-002` | `UpdateService.Install` | Operation | 执行普通更新，不自动重启主机 |
| `RPC-UPD-003` | `UpdateService.GetTimerStatus` | Unary | 周日 20:00 自动更新 timer 状态 |

Agent 不提供“执行命令”“执行脚本”或任意 unit 名称接口。

## 6. Docker 查询与容器操作

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-DKR-001` | `DockerService.ListContainers` | Unary | 状态、健康、镜像、项目、网络和保护标记 |
| `RPC-DKR-002` | `DockerService.InspectContainer` | Unary | 规范化详情，敏感环境变量值脱敏 |
| `RPC-DKR-003` | `DockerService.GetContainerLogs` | Unary | 时间、尾部行数和响应大小有上限 |
| `RPC-DKR-004` | `DockerService.GetContainerStats` | Unary | 单次读取 CPU、内存、网络、块 I/O 和进程数 |
| `RPC-DKR-005` | `DockerService.GetEngineInfo` | Unary | Engine/API 版本、存储和日志驱动 |
| `RPC-DKR-006` | `DockerService.PlanCreateContainer` | Unary | 只读校验，返回计划哈希、冲突和资源摘要 |
| `RPC-DKR-007` | `DockerService.CreateContainer` | Operation | 必须携带未过期计划哈希 |
| `RPC-DKR-008` | `DockerService.StartContainer` | Operation | 受保护策略校验 |
| `RPC-DKR-009` | `DockerService.StopContainer` | Operation | 二次确认后执行；核心容器拒绝 |
| `RPC-DKR-010` | `DockerService.RestartContainer` | Operation | 二次确认后执行；核心容器拒绝 |
| `RPC-DKR-011` | `DockerService.DeleteContainer` | Operation | 默认保留卷和镜像；核心容器拒绝 |
| `RPC-DKR-012` | `DockerService.PullImage` | Operation | 只允许批准 Registry/镜像加速配置 |
| `RPC-DKR-013` | `DockerService.PlanPrune` | Unary | 返回引用关系和预计回收空间 |
| `RPC-DKR-014` | `DockerService.Prune` | Operation | 必须携带计划哈希，跳过受保护资源 |
| `RPC-DKR-015` | `DockerService.ListImages` | Unary | 摘要、大小、标签和引用容器 |
| `RPC-DKR-016` | `DockerService.ListNetworks` | Unary | 网络、范围、子网和关联容器 |
| `RPC-DKR-017` | `DockerService.ListVolumes` | Unary | 卷、挂载、关联容器和孤立状态 |
| `RPC-DKR-018` | `DockerService.InspectImage` | Unary | 读取或按请求拉取 OCI 镜像声明，返回 Env、Ports、Volumes、Entrypoint、Cmd 与 Labels |
| `RPC-DKR-019` | `DockerService.ListEvents` | Unary | 返回 Agent 订阅并脱敏、去重、限长后的近期 Docker 事件 |

创建 DTO 使用类型化字段，不接受 Docker CLI 参数字符串。首期禁止通过创建页面启用 `privileged`、宿主机 PID/IPC namespace、任意设备或未批准的宿主机路径。

## 7. Docker 配置与 Compose

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-DCFG-001` | `DockerConfigService.Get` | Unary | 返回支持字段、脱敏配置摘要和配置版本 |
| `RPC-DCFG-002` | `DockerConfigService.Validate` | Unary | 合并未知字段、原生校验、返回差异/影响/计划哈希 |
| `RPC-DCFG-003` | `DockerConfigService.ApplyAndRestart` | Persistent operation | 备份、原子写入、重启、健康等待和自动回滚 |
| `RPC-CMP-001` | `ComposeService.ListProjects` | Unary | 识别已有项目、服务、配置来源和目录 ID |
| `RPC-CMP-002` | `ComposeService.PlanDeployment` | Unary | 模板解析、差异、依赖、卷和计划哈希 |
| `RPC-CMP-003` | `ComposeService.Deploy` | Operation | 使用现有模板部署或更新 |
| `RPC-CMP-004` | `ComposeService.ChangeProjectState` | Operation | 按依赖顺序启动、停止、重启 |
| `RPC-CMP-005` | `ComposeService.RemoveProject` | Operation | 明确保留/删除数据卷 |

`ApplyAndRestart` 必须在 API 消失后继续运行。核心容器更新不走普通 Compose RPC，而走平台维护服务。

## 8. 数据库与备份

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-MGD-001` | `ManagedResourceService.PlanAction` | Unary | 对注册资源执行只读预检并签发短时、单次计划哈希；不会解释为 Docker 容器创建 |
| `RPC-DB-001` | `DatabaseService.ListInstances` | Unary | 注册实例、引擎、版本、健康、容量和存储摘要 |
| `RPC-DB-002` | `DatabaseService.ListResources` | Unary | 数据库/Schema、账号/角色、权限和连接摘要 |
| `RPC-DB-003` | `DatabaseService.CreateDatabase` | Operation | 引擎适配器参数化创建 |
| `RPC-DB-004` | `DatabaseService.DeleteDatabase` | Operation | 二次确认，禁止系统数据库 |
| `RPC-DB-005` | `DatabaseService.CreatePrincipal` | Operation | 生成密码、最小权限；结果 Secret 只交付一次 |
| `RPC-DB-006` | `DatabaseService.ChangePrincipalState` | Operation | 禁用/启用/删除账号或角色 |
| `RPC-DB-007` | `DatabaseService.GrantPermissions` | Operation | 只接受引擎定义的权限枚举 |
| `RPC-DB-008` | `DatabaseService.RotateCredential` | Operation | 轮换并一次性交付新 Secret |
| `RPC-DB-009` | `DatabaseService.ListConnections` | Unary | 返回脱敏连接元数据 |
| `RPC-DB-010` | `DatabaseService.TerminateConnection` | Operation | 禁止终止系统/维护连接 |
| `RPC-BKP-001` | `BackupService.Run` | Operation | 调用注册备份实现，写入 HDD 临时文件后原子完成 |
| `RPC-BKP-002` | `BackupService.Verify` | Operation | 校验文件完整性和引擎可读性 |
| `RPC-BKP-003` | `BackupService.Cancel` | Unary | 仅在安全阶段取消并清理临时文件 |

数据库适配器映射到预注册实例与实现，不接受任意 SQL、JavaScript、Shell 或容器名。数据库恢复 RPC 保留编号空间但不注册服务。

## 9. 配置仓库与平台维护

| RPC ID | Service/Method | 类型 | 说明 |
| --- | --- | --- | --- |
| `RPC-CFG-001` | `ConfigRepositoryService.GetStatus` | Unary | 批准仓库、分支、提交、工作区和同步状态 |
| `RPC-CFG-002` | `ConfigRepositoryService.PlanSnapshot` | Unary | 文件清单、差异、敏感检查和计划哈希 |
| `RPC-CFG-003` | `ConfigRepositoryService.CommitAndPush` | Operation | 只提交批准文件，固定 Git 参数，记录提交 SHA |
| `RPC-MNT-001` | `PlatformMaintenanceService.RunDiagnostics` | Operation | 检查 Agent、Docker、核心服务、网络、磁盘和时间 |
| `RPC-MNT-002` | `PlatformMaintenanceService.PlanUpdate` | Unary | 镜像摘要、配置、迁移兼容、空间和回退能力 |
| `RPC-MNT-003` | `PlatformMaintenanceService.ApplyUpdate` | Persistent operation | 编排核心更新并始终保留稳定入口 |
| `RPC-MNT-004` | `PlatformMaintenanceService.Rollback` | Persistent operation | 回退镜像/配置；不执行不安全的数据库降级 |
| `RPC-MNT-005` | `PlatformMaintenanceService.BuildDiagnosticBundle` | Operation | 生成有大小/时效限制的脱敏诊断包 |

配置仓库 RPC 不接受任意仓库 URL、本地路径、提交参数或 Git 命令。仓库和允许目录由宿主机配置注册。

## 10. 超时、流控与日志

- 普通 Unary 查询默认 10 秒；慢查询必须分页或转任务。
- 流式日志和统计必须支持取消、最大持续时间、最大消息大小和慢消费者保护。
- Agent 只在状态变化、失败和管理操作时记录结构化日志；6 秒指标不写逐样本 Info 日志。
- 所有 Secret 字段在 protobuf 中使用明确类型，日志拦截器默认丢弃这些字段。
- Agent 重启后扫描未完成操作：可恢复则继续，不可恢复则标记失败并给出安全诊断码。

## 11. Compose 项目能力补充

现有 ManagedResourceService 宣告 compose.projects 能力，沿用协议 1.7 和现有 wire 消息：

- ListComposeProjects 同时发现 Docker Compose 项目与批准目录中的安装；未注册项目只读，核心资源按注册表和标签双重保护。
- PlanAction 使用 resource_type=compose-projects、resource_id=application:<slug>，动作允许 start/stop/restart/pull/redeploy。不接受客户端路径、命令、配置或额外参数。
- 预检比较 Compose 原生服务 hash 与现有容器标签，只输出服务级差异与受影响容器数量，不输出规范化配置、环境变量或 Secret。计划绑定配置输入及容器成员指纹，五分钟内一次性消费。
- RunComposeAction 执行前再次验证指纹、项目名称和受保护容器名称；启停/重启、拉取与重部署全部要求计划和管理员确认。与应用生命周期共享资源锁。
- pull 不重启服务；redeploy 不隐式拉取或构建镜像。孤立服务、配置和数据卷不自动删除；启动/重启/重部署等待所有目标服务健康。
- 当前提供服务级配置变化摘要，不提供原文编辑或逐字段 diff；项目移除和数据卷选择继续使用现有应用卸载用例。Git 同步属于独立后续能力。

2026-10-27 同容器其他路径恢复沿用minor42：ReadSource的location.Path必须为冻结历史来源Path，instance为当前实例；Stage的location.Path为独立目标。来源CID与目标CID必须一致，原只读RPC路径/摘要校验不放宽。两路径已进入既有恢复计划和永久MAC，未变更protobuf或Root schema。5fd8d3b已真实网页/Root/HDD验收，见[证据](qa/CONTAINER_FILE_RESTORATION.md)。

2026-10-27 内部历史属性发布引擎6e088f4已通过真实Docker/HDD验证，但未安装、未增加protobuf或对外能力。未来签名Stage须将restoreSource(captureId/captureHash/path)整体入请求MAC；不允许浏览器或API提交原始UID/GID/mode。新恢复root journal schema4由旧reader拒绝，原1/2/3不变。产品仍minor42、仅内容恢复，见[属性引擎证据](qa/CONTAINER_RESTORATION_ATTRIBUTES.md)。

2026-10-27：minor43已安装于06b6eed Agent/维护入口。ContainerUploadHeader字段10 restore_source(capture_id/capture_hash/path)整体入现有内容指纹与单次签名；SDK仅在major1/minor43且独立属性及历史能力齐全时发送。Root由完整HDD来源派生普通属性，schema4/专用32KiB回执及封存预算；旧普通header和schema1/2/3不变，低版旧reader拒绝新恢复。实际签名两次发布/来源篡改/重放/错误摘要拒绝已通过；业务显式策略/迁移和页面仍待，见[安装态证据](qa/CONTAINER_RESTORATION_RPC.md)。


## 12. 归档复制执行候选（尚未安装）

ContainerRecycleArchiveService 的 Plan/Reserve/Apply/Inspect/Discard 已有源码执行映射。独立请求域绑定完整 Protobuf 与方法、actor/context及新执行/原清理/原来源，SDK最小版本1.59及显式archive capability；当前Agent源码仍1.58且不宣告此能力，不能据服务描述符推断安装就绪。

固定 Root transport 只允许五动作和内置模块，自己的archive journal/共享restore claims/应用目录可写，source/purge/HDD只读；仅本单元加入CAP_CHOWN，不加SYS_ADMIN。driver Ready绑定Invocation前没有操作字节，单行64KiB/Archive JSON深度16、其他驱动仍8；结束必须结果+EOF/成功退出。依赖SOURCE_NOT_FOUND不是私有操作NOT_FOUND，不得被SDK转成未执行。

原生探针、版本切换、标准安装与实际正向签名RPC/HDD仍待完成；候选测试、实际沙箱保护和保持边界见[执行候选](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_EXECUTION_CANDIDATE.md)。
