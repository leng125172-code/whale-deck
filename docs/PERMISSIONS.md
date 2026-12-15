# WhaleDeck 权限矩阵

## 网站证书权限

联网检查只为本人记录已撤销的证书指纹。记录前锁定所属用户的证书并复核公开材料，事务提交前再次核对管理员权限和原登录。权限失效会回滚撤销记录和审计。

联网检查仅限证书所属管理员，需要有效登录、同源、CSRF 和明确确认。每次下载前与返回前复核归属、版本和权限。

证书 API 沿用 `Administrator` 策略，并由 `WebsiteAuthorization` 复核当前身份目录及有效 BFF 登录。所有读取和写入均按本人归属筛选；管理员不能管理他人的证书。普通用户默认没有该入口权限。

| 操作 | 额外要求 |
| --- | --- |
| 列表、公开信息 | 只返回本人的活动证书；不返回私钥或密文 |
| 本机信任检查 | 当前管理员和有效登录；检查前后读取本人的活动证书并核对指定版本，不读取私钥列 |
| 导入、自签名、替换 | 同源、CSRF、操作编号和预期版本；提交前再次授权 |
| 删除 | 明确确认及预期版本；只移除本人的私钥密文 |
| 查询操作结果 | 同一用户、同一原登录和操作编号；未查到不能作为写入失败的证明 |

保存和删除尚未改变站点 HTTPS 或系统信任库。私钥可用状态不等于证书受信任。细节见[证书功能与测试](qa/WEBSITE_CERTIFICATE_MATERIAL.md)。

2026-11-04 b880208安装/实际身份分项通过，Agent权限/user NOPASSWD与7配置保持。新取消保持原登录/key/id且无执行；另新管理员恢复列表200/no-store、原owner404，普通4GET/4POST403与UI请求0，各新上下文4匿名401/正常双端退出通过。两个新认证上下文不替代原失败的普通上下文。[覆盖、真实取消和认证补验及边界](qa/CONTAINER_RECURSIVE_ACL_AUTH_RELEASE.md)。

2026-11-04 c020c24真实管理员七类递归ACL分项通过，但第三批止于Ready重载丢入口；本轮未走到普通/匿名矩阵和原上下文正常双端退出。b880208只在初次身份未知时保留opaque引用，仍无身份/权限、清私有位置；401/403、降权/换主体和退出清理有新增回归，候选未部署、实机原因未定。[真实分项、三次失败与修复候选](qa/CONTAINER_RECURSIVE_ACL_REAL_UI_PARTIAL.md)。

2026-11-04 c020c24标准覆盖及安装权限/UDS/受限helper核验通过；7配置/user NOPASSWD策略保持、Agent未扩权。新恢复列表与原键GET实测匿名401，尚无本批真实管理员/普通用户页面或文件操作；既有模拟回环403不能补签实机授权矩阵。[标准发布、生产迁移与未验边界](qa/CONTAINER_RECURSIVE_ACL_RELEASE.md)。

2026-11-04 递归ACL管理员API候选c020c24：全部入口Administrator/NoStore，写入沿用BFF Cookie/CSRF/Origin；原登录才可确认原计划，当前其他管理员仅核对异常/明确处置。严格字段presence/数值0/default null与空目录清除不可互换，脱敏拒绝不回显目标。回环MVC权限/CSRF与页面测试通过，但身份目录/仓储/Agent为夹具，不补签实时Authentik或安装态故障。通用任务重试在后端和Vue明确禁用；无Agent授权/sudo扩展。[候选、失败与未验边界](qa/CONTAINER_RECURSIVE_ACL_API_UI.md)。

2026-11-04 28062da来源摘要已部署真实验证：正常Authentik/Vue另一管理员有限7字段/三次200-no-store、普通HTTP403/匿名401、原owner恢复404、原version一次明确ack及双端退出。另新管理员只读补验普通意图200 JSON null/恢复7字段仍200/owner404。不是新的全部实时撤权或异常响应实机矩阵。 见[实际来源UI与发布边界](qa/CONTAINER_ACL_RECOVERY_SOURCE_REAL_UI.md)。

2026-11-04 新增候选权限边界（未部署）：GET /api/v1/files/container-acls/recovery/{id}/restore-source 仅当前实时管理员可读，服务在仓储读取前后验证身份，校验已存请求/计划/回执绑定后投影7字段；另一管理员可读有限历史摘要，仍不能访问原owner /restores/{id}。匿名401/普通403/当前撤权403；200 JSON null仅合法普通ACL，损坏、缺失与来源依赖失败不得降级为null。没有完整ACL、Location、SourceInstanceId、digest或授权hash输出，也不改变确认/处置写入授权。 见[候选与验收边界](qa/CONTAINER_ACL_RECOVERY_SOURCE_UI.md)。

2026-11-04 实机接续：b69302b不重发，恢复写后同CID实例变化与原正常退出组合、不同管理员明确处置和跨容器目录保护通过；PID/StartedAt变化但原实例/来源及Root Unknown/null确认不改，133旧HDD原件保持。无新生产schema、RPC或授权扩大，见[实例变化事实与未验](qa/CONTAINER_ACL_RESTORE_INSTANCE_CHANGE.md)。


2026-11-04 接续实机：b69302b不重发，恢复写后目标消失的Unknown/不同管理员明确处置与跨容器目录延期释放已验收；canonical来源和恢复专属审计/原执行Failed、Root Unknown与null确认保持，管理员通用面板尚无来源专属展示。无新协议/生产schema/授权，见[实际证据与范围](qa/CONTAINER_ACL_RESTORE_UNKNOWN.md)。


2026-11-03 接续实机证据：b69302b不重发，历史恢复写后Agent重启及原任务摘要/正常退出、独立核验通过；当前Agent1772448、维护1688513，152维护样本正常，旧128份HDD元数据保持。来源捕获缺Job证据的首轮失败与工具修正保留，无新协议/数据库schema或授权扩大，见[真实事实与未验范围](qa/CONTAINER_ACL_RESTORE_POST_AGENT_RESTART.md)。


2026-11-03 实际接续：b69302b限定历史GET超时/软分页修复已标准覆盖，六组件与16helper同源、生产恢复列/18CHECK保持；公共8080完整128份读取及真实Vue恢复写后移组/停用、独立只读复核通过。Agent最小授权/user NOPASSWD保持；无新协议minor或数据库schema。失败探测和独立账号检查重叠分别保留，其他故障、递归ACL/恢复及删除仍待，见[实际发布与范围](qa/CONTAINER_ACL_HISTORY_TIMEOUT_RELEASE.md)。


**2026-11-03 写后撤权保留移组分项，历史读取503阻断整批**：原写后移组真实403/forbidden/引用null，当前不同管理员Recovery GET200且原Owner恢复GET404，通过但不补签停用或任务中心UI。b69302b仅限定规范CID/capture历史GET的35秒代理与有界只读分页，不扩写请求、其他API、Authentik优先级或Agent权限；候选测试不代签部署/人类整链，原user NOPASSWD与7配置保持。待覆盖后新资源复验。[边界](qa/CONTAINER_ACL_HISTORY_TIMEOUT.md)。

**2026-11-03 恢复写后取消和原Worker强杀实机通过**：实际已写目标时，页面明确一次取消或准确Worker SIGKILL，不改Root/SQL/时钟；产品结束helper并按真实完成事实保留Succeeded/Completed、新版本和ACL，不自动撤回。原当前ACL已先留HDD，来源/两类前像分列；原登录读取正确wrapper/来源并正常双端退出，4真PNG/独立核验/准确清理通过。两宿主和7配置/user NOPASSWD保持，剩余写后撤权/Unknown等继续。[边界](qa/CONTAINER_ACL_RESTORE_POST_CHANGE.md)。

**2026-11-03 恢复写入前原进程中断严格实机通过**：仅预检无其他任务/九类意图及无关transient后，准确原Worker SIGKILL或Agent服务重启；不变更身份/时钟/SQL，由产品结束helper。原恢复Failed/Interrupted而非用户Canceled，当前原件HDD和旧来源分列保持；原登录读取正确恢复wrapper/来源后正常双端退出，4真PNG/独立核验/准确清理通过。维护PID/7配置及user NOPASSWD保持，Agent最小权限未扩大；写后/Unknown/来源异常等仍待。[事实与边界](qa/CONTAINER_ACL_RESTORE_RESTARTS.md)。

**2026-11-03 恢复写入前实时移组/停用真实签收**：原正权限仍余7138.461/7137.025秒，仅变更准确生成身份；产品4.938/4.858秒停原helper，原恢复路由均403，移组me200非管理员→forbidden、停用me403→login，引用清空、取消POST0/SQL取消时间null。原恢复Canceled/Aborted、旧来源/新当前HDD/完整源保持，4真PNG/独立核验/准确清理通过；被撤权上下文没有正常退出回执，Agent/开发sudo未扩或撤销，其他切点/故障仍待。[安全与证据](qa/CONTAINER_ACL_RESTORE_REVOCATION.md)。

**2026-11-03 恢复原登录取消/正常退出写入前分项实机通过**：当前ACL备份已验证、尚未写目标时，真实管理员明确取消一次或从原上下文正常双端退出（取消POST0）；产品5.434/5.575秒结束绑定helper，Canceled/Aborted，全源/旧来源/新当前原件保持。严格3PNG/状态视口、独立复核/准确身份清理通过，配置与最小授权不变；本批不代签实时撤权、其他恢复切点/故障或递归ACL。[事实与剩余](qa/CONTAINER_ACL_RESTORE_FAULTS.md)。

**2026-11-03 ACL恢复实时身份常规整链已真实签收**：cad6182/1.52正常覆盖，最小授权与7受保护配置保持。新管理员正常Authentik→Vue显式预检确认→实际文件/HDD恢复5完成/1取消，所选历史与恢复前当前ACL备份分列；普通用户恢复3GET/3POST均403、UI请求0，正常双端退出后3GET均401，两原上下文退出及独立复核通过。无Cookie注入或本地密码；本批不补签恢复进行中撤权/Unknown等故障或递归ACL。[边界与证据](qa/CONTAINER_ACL_RESTORE_REAL_UI.md)。

以下旧日期条目保留各自当时的版本与“未部署/未验”边界，按时间顺序阅读，由上条本批记录接续，不作为当前运行状态。

**2026-11-03 ACL历史路径身份边界修复候选，生产仍旧版**：CI证明旧helper读完后仅比dev/inode不足，5423433 pin原FD并双重九字段/namespace/映射复核，避免回收inode漏检并检查同inode变更；只读CAP/Root隔离不扩。30历史/469文件临时目录检查通过，新恢复普通/匿名/真实退出/当前ACL先留原件门禁已写，未运行，仍需CI、正常覆盖及实机证明。[失败、修复与边界](qa/CONTAINER_ACL_RESTORE_RELEASE_PREPARATION.md)。

**2026-11-03 ACL历史恢复API/Vue候选3fd7f5f，未部署**：Administrator/BFF/CSRF/Origin、实时管理员/原登录及严格来源选择字段齐接；返回来源前复核、跨登录/容器拒绝和读取中止不登记，确认/取消原新执行ID。Vue只恢复所选单ACL类型，明确新预检和确认，源变化/旧实例/过期禁确认、原引用接续/退出清理和其他写入互锁；不保存ACL正文。4361 Unit/488 Integration（7默认跳过）及1059前端Unit通过，身份/Agent/仓储均夹具；没有真实人类/当前ACL原件HDD恢复证据，运行08b2bb8/1.52保持。[安全与验收边界](qa/CONTAINER_ACL_RESTORE_WEB.md)。

**2026-11-03 ACL历史恢复内部候选47e3ba1，未部署**：实时管理员和原登录前后复核；输入只选capture/digest及当前版本，目标ACL由权威源派生，每次仅access或default，不递归。完整来源冻结并受MAC/SQL不可变保护，登记/规划/确认/首次写入复核；源变更阻止新写入，已有原执行回执优先观察，不把Unavailable当不存在。沿用原Agent最小能力/共享写入锁与当前ACL先备份规则；没有新管理员恢复API/Vue或真实人类/文件/HDD恢复证据。冻结4361 Unit/463 Integration（7默认跳过）和双隔离PG门禁通过，身份/源/Root仍夹具；生产保持08b2bb8/1.52及原11核心。[安全与未验边界](qa/CONTAINER_ACL_RESTORE_PERSISTENCE.md)。

**2026-11-03 ACL历史真实权限常规整链通过**：运行08b2bb8/1.52，正常Authentik管理员Vue读取2页/8原快照，普通原会话两历史GET403且页面forbidden、原会话正常双端退出后两GET401；两个可见上下文正常退出及独立核验通过。读审计仅hash/摘要、原件不变，无新增Agent/恢复授权；实时撤权与进行中取消组合未补签。[严格事实与失败](qa/CONTAINER_ACL_HISTORY_REAL_UI.md)。

**2026-11-03 ACL历史业务候选e83bad0，未部署**：两只读GET仅当前管理员及活跃原登录可用；实际RPC后和持久读取审计后再授权，坏证明/审计失败/撤权不返回ACL。拒绝重复或额外query、跨CID/实例/路径/摘要；普通用户零请求，UI关闭/身份变化丢弃迟到结果。无新Agent授权/恢复接口，31 HTTP夹具与89生产预览不算真实Authentik验收。[完整边界](qa/CONTAINER_ACL_HISTORY_WEB.md)。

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

**2026-11-03 ACL任务安全摘要候选2491add/9b419c2**：新增预检/执行/Unknown/明确处置的15字段受限摘要，与任务/事件同事务保存；读取校验原意图/执行ID、阶段、状态和严格字段，未知/错误数据不原样返回。Vue展示真实三态、普通模式与历史回执，预检不冒充已修改，处置不冒充恢复；旧任务不补造历史，成功/失败空文案已区分。摘要源码候选与回归已验证，运行仍633a2ca/1.51，未部署、未签收真实身份/文件/HDD页面整链。[候选与验收边界](qa/CONTAINER_ACL_JOB_RESULTS.md)。

2026-11-03 ACL写后失权实机：8d93fbe原正快照余7163秒时移组/停用，约4.8秒停helper、原用户GET403及真实/forbidden或/login/私有引用清空；已发生ACL事实最终Succeeded/Completed，写后九字段/版本/迟到Apply保持、2HDD/4Job/8审计、独立原件与清理通过。不同当前管理员正常BFF只读GET200和HTTP双端退出通过，后续0b7d43c真实任务中心原执行ID/Succeeded只读页面与正常退出通过，管理写0/原SQL不变，完整结果摘要仍待。56边界/语法、6有效PNG、11核心healthy，运行仍633a2ca/1.51。[角色、历史与边界](qa/CONTAINER_ACL_POST_REVOCATION.md)。

2026-11-03 ACL Unknown严格复验：d977c7a新资源原容器准确消失，原页面正常退出后Unknown/null/原HDD与MAC/源保持；另一容器目录四次真实延期[2,4,6,8]，不同管理员小屏先暂不处置再唯一ACK，原Job Failed/Acknowledged、Root/HDD/迟到Apply仍Unknown，目录原ID才发布且Vue视口可见。52边界/语法、5 PNG、独立原件/清理及11核心healthy通过；首轮初始排队误计及视口不足已明确拒绝，非整体首轮通过。其他组合/递归恢复/删除继续。[实际失败与复验](qa/CONTAINER_ACL_UNKNOWN.md)。

2026-11-03 ACL写后实机：517c42a两新资源真实目标ACL已写、Root仍Applying时取消/Worker强杀，最终原任务Succeeded/Completed，未误报未修改；原字节/inode/属主/mtime/default ACL/xattr保持、实际新access ACL/ctime及写后九字段/版本在迟到原Apply前后不再改变。2HDD/4Job/9审计、42采样自然租约、原上下文退出/4 PNG/独立原件与准确清理通过；54边界/语法通过、11核心healthy，运行仍633a2ca/1.51。其他写后/Unknown/跨写入/递归恢复/删除继续。[写后事实与边界](qa/CONTAINER_ACL_POST_CHANGE.md)。

2026-11-03 ACL写入前重启实机：ed241e9两新资源Worker实际SIGKILL/原自然租约42采样和Agent实际重启/维护152采样均通过；产品0.116/0.015秒停helper、原任务Failed/Interrupted而Root Aborted，完整源/两类ACL/2HDD/4Job/8审计、原上下文退出及独立原件/清理通过。Agent PID3288068/维护3122598，运行仍633a2ca/1.51，11核心healthy。47边界/语法通过，写入后/Unknown/跨写入、ACL递归恢复/删除继续。[重启与实际租约](qa/CONTAINER_ACL_RESTARTS.md)。

2026-11-03 ACL原登录实时移组/停用实机：冻结f3ca007、运行633a2ca不重发；原正快照余7164秒以上，仅变更准确临时身份，产品约5.2秒停helper，旧任务403、原页面分别/forbidden和/login，引用键null、取消POST0。Canceled/Aborted、完整源/两类ACL/2HDD/4Job/8审计与独立原件/准确清理通过，四真实PNG/38边界与语法通过。仅写ACL前切点；重启/变更后/Unknown/跨写入、递归恢复/删除继续。[实际证据](qa/CONTAINER_ACL_REVOCATION.md)。

2026-11-03后续ACL故障实机：633a2ca不重发，78479ec两新独占资源在Preparing/HistoryVerified、尚未写ACL时真实页面取消/正常双端退出通过；原任务Canceled/Aborted、全源/两类ACL不变、2HDD/4Job/9审计、独立只读与准确清理通过，320×600暗色按钮在视口内。22离线与语法通过、未知登记/活动/Unknown失败清理保留源；11核心healthy，仅Worker正常启停。其余变更后/撤权/重启/Unknown/跨写入、ACL递归恢复和删除继续，不计完整权限。[证据与边界](qa/CONTAINER_ACL_FAULTS.md)。

2026-11-03 ACL实机更新：633a2ca已标准覆盖并应用生产迁移，0668215/21依赖的正常Authentik→Vue→SQL/Worker→Agent→实际ACL/HDD九场景及独立核验首轮通过。8成功/1预检取消、显式0/mask/default清空、原字节/inode/属主/另一ACL/子项、8HDD/35审计/17 Job、同上下文正常退出与实际普通/匿名拒绝通过。准确清理/11核心不变且healthy，开发sudo不改；不计异盘或完整ACL，进行中故障/Unknown/跨写入、递归/恢复、删除继续。[实际事实与边界](qa/CONTAINER_ACL_REAL_UI.md)。

2026-11-03 ACL API/Vue候选更新：062e361已接实际永久业务的管理员端点/完整条目与mask预览/原登录/明确确认/取消/原key恢复及当前管理员Unknown处置；严格0/缺字段/重复与三态原回执检查、旧写入互斥和退出提示清理保留。4272 Unit/432 Integration（7默认原生跳过）、972前端Unit及43+156两组生产预览通过，页脚越界修复；未部署，无真实Authentik/ACL文件/HDD业务整链，不把前批机器RPC和隔离PG拼接作本批真人验收。[候选与边界](qa/CONTAINER_ACL_WEB_UI.md)。

2026-11-03 ACL永久化候选更新：72d678e已接具体EF/迁移17个CHECK、原登录/原回执MAC与历史不可改、自然租约/CAS和十方双向保护；c9c9265补专用消息排除/通用重试拒绝。4272 Unit/364 Integration（7原生默认跳过）及双隔离真实PG完整门禁与独立清理通过。未部署/生产ACL表不存在，无管理员API/Vue、实际Worker或真实身份文件/HDD业务验收，原Root/身份/时钟为合成；不据此前批机器RPC拼接真人整链。[实现和边界](qa/CONTAINER_ACL_PERSISTENCE.md)。

2026-11-03 ACL内部业务更新：41f02fb已接登录绑定/实时授权、原计划明确确认、结构比较/深复制及原任务Inspect优先恢复，回执独立MAC保护原ACL类型/模式/历史及三态；Unknown不重做、不篡改历史，处置使用原执行ID。4270 Unit/363 Integration（7默认原生跳过）与8范围通过；仍无具体EF仓储/共享保护/Worker/API/Vue或真人业务验收，无发布和默认User扩权，运行沿前批4a58961/1.51。[实现与验收边界](qa/CONTAINER_ACL_WORKFLOW.md)。

2026-11-03 ACL1.51安装态权限已真实签收：4a58961固定helper/独立签名四RPC、13预检及4执行绑定拒绝通过，显式ID0与缺ID/权限分开、core/只读根/错域/过期/重放拒绝，真实初始namespace/准确FD非IDMAP通过，无CHOWN/SYS_ADMIN。9操作及8HDD/原inode/非目标ACL/迟到原签名请求不重写、独立清理通过；仅受信机器调用，不是人类Authentik/BFF/永久意图/页面授权验收，默认User不扩权。两次写前失败及真实入口工厂回归保留，开发user NOPASSWD/密码未改。[实际证据与未验边界](qa/CONTAINER_ACL_AGENT_RPC.md)。

2026-11-03后续ACL协议候选6a62027：独立四RPC/完整message与method签名/短时单次capability，ID与permissions presence严格，SDK必须1.51专属能力。fixed unit无CHOWN/SYS_ADMIN，namespace与准确FD mount映射未证明即拒绝；旧chmod/chown不放宽。当前无ACL HTTP/永久意图或默认User扩权，宿主未安装新helper，真人权限/在途撤权及实际签名UDS仍待。测试夹具与实际只读依赖证明不当作人类授权验收。[候选和边界](qa/CONTAINER_ACL_RPC.md)。

2026-11-03 ACL底层候选记录：ed50dc1单次仅替换显式access或default ACL，named条目须显式mask/数值ID，default限目录，保留另一ACL/原inode与HDD旧属性；fsync失败不误签完成。已有普通chmod/chown遇ACL仍拒绝，不借新模块扩大旧入口。当前未安装，无新增RPC/HTTP/Vue/默认User或Agent授权；候选实盘只为本轮自有资源，真实人类权限与namespace映射仍须接入验收。[候选与实际边界](qa/CONTAINER_ACL_ENGINE.md)。

2026-11-02后续实机：递归所有者原目标消失后保留Unknown/18待证明，宿主实际1项修改单独保留；不同当前管理员真实页面五计数、先暂不处置再唯一确认后才释放保护。另一自有容器原目录任务在保护期间至少四次自然延期、无Root写入，确认后同一ID才发布并在Vue可见。原/新上下文正常双端退出与准确清理通过；Unknown汇总0不表示零修改，不以QA改SQL/时钟/缓存放行。仅该跨容器目录组合签收，其他类型/故障、ACL/删除继续，默认User与Agent授权未扩大。[真实授权与保护证据](qa/CONTAINER_RECURSIVE_OWNERSHIP_UNKNOWN_BARRIER.md)。

2026-11-02后续实机：递归所有者首项实际fchown后，只移除本轮新账号管理员组或停用本轮新账号；原正权限快照仍余7161/7162秒，产品3.951/4.255秒结束原helper、保留原Partial与五计数，不续做。旧任务403，移组me200非管理员/forbidden、停用me403/login；取消POST0，不以撤权或身份删除冒充正常退出。另一位新管理员真实页面五类dt/dd、先暂不处置再唯一确认及其正常双端退出通过；原Subject/Root/HDD不改。旧引用只签当前region/sessionStorage提示重载清理，不泛称其他标签页/路由/持久缓存；其他模块实时撤权仍待，默认User/Agent授权不扩大。[实际身份与页面证据](qa/CONTAINER_RECURSIVE_OWNERSHIP_REVOCATION.md)。

下列各候选/实机记录保留当批“尚待”事实；递归所有者已验分支以本条及专项证据为准，目标消失Unknown/跨写入和其他切点仍待。

2026-11-02后续实机：递归所有者原Worker SIGKILL后，原SQL租约/保护保持至自然到期，仅观察恢复原Partial；固定Agent重启后也不续做。两套当前另一管理员须实际页面先暂不处置再确认，原Root/五计数/历史/主体不改。宿主强杀/重启是本轮预检后QA权限操作，不授予普通面板用户停止受保护核心的能力。其余撤权/Unknown等继续。[进程与授权证据](qa/CONTAINER_RECURSIVE_OWNERSHIP_PROCESS_RESTARTS.md)。

2026-11-02后续实机：递归所有者首项实际fchown后，页面取消及原身份/原实例保留的正常双端退出均通过；退出时原账号/组仍有效且权限快照未到期，取消POST0、旧任务401/引用清空，不以账号删除冒充正常退出。两个新管理员分别经真实页面先取消处置再明确确认，原五计数/历史与主体不改，原执行Failed/Acknowledged。其他实时撤权/故障仍待，不扩普通User权限。[实际证据](qa/CONTAINER_RECURSIVE_OWNERSHIP_PARTIAL.md)。

2026-11-02后续实机：b1fafed管理员真实登录及递归所有者常规6场景、原key/原登录计划与执行事实已签收。退出观察器时序失败保留，另身份纯UI退出补证BFF401/Authentik403，未重复fchown；普通8路403/匿名4路401在原CID移除后验证原永久任务/路由，不能写成原CID存活时的写入实测。默认User不扩权，进行中撤权及同上下文完整退出仍待。[证据与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_REAL_UI.md)。

2026-11-02后续a806f56新增管理员专用递归所有者HTTP与Vue候选：显式UID/GID（0为root）、严格字段/确认/版本/幂等键，Cookie/CSRF/Origin/实时权威身份与原登录授权，原引用查询和跨登录拒绝。部分/未知仅当前管理员明确处置后请求原任务释放，实际计数/历史不可改；新引用随降权/退出清理，不存私有计划或路径。54项新传输/真实回环MVC、77项前端合同与44项生产预览浏览器通过；身份/仓储/Agent为测试夹具，**未部署/未真实Authentik或文件/HDD页面验收，不增加普通User授权**。[候选与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_WEB_UI.md)。

2026-11-02后续候选a19f5c4将原登录/幂等请求、当前身份编排接至真实EF仓储及专用Worker，保留90秒租约、Started后不再Apply、Partial/Unknown需明确处置和原Root事实不可变；新任务与主机锁/七类旧容器写入构成九方双向SQL/路径/预算保护。双隔离真实PG验证不等于人类授权或真实文件验收；**本批没有HTTP/Vue入口、默认User扩权或宿主授权变化，未发布**。[持久化与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_PERSISTENCE.md)。

2026-11-02内部业务候选7a94733已接当前权威管理员与原BFF登录：读写返回前复核，取消前再复核，执行期间每6秒检查授权/取消/租约；其他当前管理员只能经明确确认、原执行ID的永久Discard fence与返回后的再次授权申请释放Partial/Unknown保护。目标UID/GID必须显式（0表示root），不自动沿用原属主或执行身份。可信最终回执的内部归档不依赖操作者仍获授权，不会据此再次Apply或释放Partial/Unknown。**无HTTP/Vue入口或新增默认User权限，未接具体永久仓储/Worker，也未做本批真人权限验收**。[候选与边界](qa/CONTAINER_RECURSIVE_OWNERSHIP_WORKFLOW.md)。

2026-11-02后续实机：递归所有者1.50已在22906f5安装，独立方法/内容签名、显式UID/GID（含0:0）及core/只读/缺失/篡改等16项拒绝边界已真实通过，新受限unit仍独立于旧chmod；[安装态证据](qa/CONTAINER_RECURSIVE_OWNERSHIP_AGENT_RPC.md)。这不是人类Authentik/BFF授权、永久业务共享保护或页面签收；下方候选记录保留，默认User未获得新管理能力。

2026-11-02递归所有者内部授权候选：1.50独立四RPC仅接受完整请求/方法绑定的短时单次capability，UID/GID必须显式提供；新受限unit单独具备CAP_CHOWN，旧递归chmod不扩大。没有新增浏览器授权入口或默认User能力。永久业务接入时仍须Authentik当前管理员/原登录与资源/核心保护、确认及在途撤权；本批仅候选协议/SDK/传输检查，不等于真人权限验收。见[签名与安装候选](qa/CONTAINER_RECURSIVE_OWNERSHIP_RPC.md)。

2026-10-30后续权限设计：`PERM-AI-PROVIDER-EDIT-OWN`须额外显式授予，本人可聊天不等于可配置连接/读密钥；实例连接沿用管理员`PERM-AI-CONFIGURE-SERVICE`，共享只授予使用权。`PERM-PET-ACTION-OWN`同时检查原生成与当前pet/会话/模型包/期限，AI只选择已登记动作表情，不取得URL/任意代码/SDK/宿主能力，不覆盖用户睡眠/隐藏/直接操作。[供应商/Live2D授权及拒绝门槛](AI_PROVIDERS_LIVE2D.md)尚待实现，包含真实匿名/跨用户/撤权/CSRF/Origin/Secret隔离验收。

2026-10-30酒馆/看板娘新增权限**设计待实现**：`PERM-AI-USE`须显式授予；`PERM-AI-READ-OWN/EDIT-OWN/GENERATE/IMPORT-EXPORT`逐资源/模型授权，`PERM-AI-CONFIGURE-SERVICE/EXTENSION-MANAGE/SHARE`独立管理，`PERM-PET-CONFIGURE-OWN/STATE-OWN`和`PERM-AI-BALANCE-READ-OWN`仅本人。完整[权限/资源及工具安全契约](AI_TAVERN_MASCOT.md)与[验收账本](AI_TAVERN_ACCEPTANCE.md)覆盖匿名/普通/管理员/跨用户、CSRF/Origin、退出/两小时复核、Worker发出请求前及在途撤权。管理员不默认读全部聊天/余额，AI不继承操作者宿主管理能力；模型输出/角色卡/扩展脚本不构成运维授权。ST原生密码、登录和资料映射Authentik/BFF，不开第二身份源；下方既有User默认权限不因此自动扩大。

2026-10-21范围覆盖：当前为[单工作站59项](SCOPE_SINGLE_WORKSTATION.md)，不建立企业tenant、节点角色、订阅或邀请体系。保留Authentik管理员/普通用户、本人门户，以及按Subject/稳定组ID授予的开发空间动作；Worker最小授权、二次确认、资源归属和跨用户拒绝不变。下面P5租户描述是旧范围，不作为新权限实施要求；开发期sudo不传播到产品。

正文搜索 **5e131e9/RPC1.29已安装签收**：真实管理员Cookie/CSRF/Origin与实际UDS读取、独立非管理员403、匿名401、缺CSRF400/外源403和保护项403通过；源码双根授权/返回前管理员复核测试保持。320/1440明暗真实网页通过且无管理写请求，见[最终证据及测试修正](qa/FILE_CONTENT_SEARCH.md)。以下“源码候选/未部署”为历史，不据此放宽其他文件功能或宣告全部76项完成。

正文搜索1.29源码候选（尚未部署）：匿名与普通用户拒绝；当前管理员通过BFF读前/返回前两次授权，身份过期或降权不返回片段。`POST /api/v1/files/content-search`是仅查询的POST，需要Cookie、CSRF和同源Origin，不生成写任务/幂等记录或自由命令。根目录必须同时声明`files-list`与`files-download`，不能靠仅列表/仅下载获得正文遍历。前端按登记动作显示正文页签，普通用户不挂载管理页；两类搜索切换/变更根目录/取消时清除迟到私有结果。源码能力不等于实机签收，见[证据](qa/FILE_CONTENT_SEARCH.md)。

范围修订：2026-10-13 [P0–P5 基线](GOAL_P0_P5.md) 解除了旧 HOLD，但没有解除核心资源/默认拒绝策略。旧矩阵继续保护当前实现；新增恢复/文件/网络/终端等动作使用专用权限，P5 团队/租户委派显式授权，普通用户不会自动获得管理员能力。开发期 user 的 NOPASSWD:ALL 属于用户授权的宿主机临时环境，不授予 API/Worker/System 主体全量 sudo，也不取消产品权限校验。其撤销与密码更换由用户手动负责。

本文定义身份来源、权限动作、字段可见性、资源保护和确认等级。Authentik 是身份与用户组唯一事实来源，WhaleDeck 不维护本地密码或重复用户资料。

新增开发空间的 `PERM-DEV-*` 见 [资源级开发权限](DEVELOPMENT_WORKSPACES.md#7-权限与隔离)。管理员可配置资源和委派权限，显式授权的开发者只管理本人/被授权空间；默认 `User` 不自动变为 Developer。本人空间终端不等于宿主终端，访问个人报告也必须验证空间与 run 归属。开发期宿主 `user` 的 sudo 授权不会传播到工作负载。

## 1. 主体类型

| 主体 | 来源 | 能力 |
| --- | --- | --- |
| `Anonymous` | 无有效会话 | 登录、健康检查、Docker 维护加载页 |
| `User` | 已登录且不属于管理员组 | 普通首页、公共门户、本人门户 CRUD、本人会话与退出 |
| `Administrator` | 属于配置的 Authentik 管理员组 | 全部已启用管理功能，但仍受资源保护策略限制 |
| `System` | Worker/计划任务专用主体 | 只能执行任务类型声明的最小能力，不继承管理员全部权限 |

管理员组通过稳定组 ID 或名称配置。部署必须验证该组存在，不能把任意第一个组当作管理员组。

## 2. 权限解析与失效

1. 登录时读取 Authentik Subject、账户状态和用户组。
2. BFF 建立 HttpOnly Cookie，只保存最小会话标识和权限版本，不向浏览器保存 OIDC Token。
3. 权限快照最长缓存 2 小时；到期后重新向 Authentik 校验。
4. 用户被禁用时会话失效；移出管理员组时降为 `User`。
5. 权限下降后拒绝后续管理请求，并取消该用户尚未开始的管理任务；已进入不可取消阶段的任务按安全策略完成或回滚。
6. Authentik 不可用且缓存仍有效时可沿用旧快照；超过 2 小时后默认拒绝管理能力。
7. 每个管理 API、后台任务入队和 Agent 能力签发都必须服务端授权，不能依赖前端菜单隐藏。

2 小时窗口是已确认的可用性/即时撤权折中。需要紧急撤权时，管理员必须同时撤销 WhaleDeck 会话或停止对应用户的会话记录。

## 3. 权限动作

### 3.1 首页、门户与会话

| 权限 ID | User | Administrator | 说明 |
| --- | --- | --- | --- |
| `PERM-SESSION-READ-OWN` | 是 | 是 | 查看本人最小会话信息 |
| `PERM-SESSION-LOGOUT-OWN` | 是 | 是 | 退出本人会话 |
| `PERM-OVERVIEW-PUBLIC` | 是 | 是 | 平台聚合状态，不含敏感详情 |
| `PERM-OVERVIEW-ADMIN` | 否 | 是 | 完整主机、容器、数据库和监控概览 |
| `PERM-PORTAL-READ-OWN` | 是 | 是 | 本人和公共门户 |
| `PERM-PORTAL-WRITE-OWN` | 是 | 是 | 本人门户 CRUD/排序 |
| `PERM-PORTAL-MANAGE-PUBLIC` | 否 | 是 | 发布、修改、撤下公共门户 |

### 3.2 容器、镜像与 Docker

| 权限 ID | User | Administrator | 保护策略 |
| --- | --- | --- | --- |
| `PERM-CONTAINER-READ` | 否 | 是 | 敏感环境变量始终脱敏 |
| `PERM-CONTAINER-CREATE` | 否 | 是 | 禁止高危 runtime 参数 |
| `PERM-CONTAINER-START` | 否 | 是 | 控制面核心容器只允许维护流程 |
| `PERM-CONTAINER-STOP` | 否 | 是 | 二次确认；核心容器拒绝 |
| `PERM-CONTAINER-RESTART` | 否 | 是 | 二次确认；核心容器拒绝 |
| `PERM-CONTAINER-DELETE` | 否 | 是 | 二次确认；核心容器拒绝 |
| `PERM-CONTAINER-LOGS` | 否 | 是 | 行数、时间和大小受限 |
| `PERM-IMAGE-PULL` | 否 | 是 | 只允许批准 Registry/镜像加速 |
| `PERM-IMAGE-PRUNE` | 否 | 是 | 计划哈希、引用检查、二次确认 |
| `PERM-COMPOSE-MANAGE` | 否 | 是 | 批准目录和现有模板 |
| `PERM-DOCKER-SETTINGS` | 否 | 是 | 白名单字段、配置备份和回滚 |
| `PERM-DOCKER-RESTART` | 否 | 是 | 二次确认、Agent 持久任务、维护加载页 |

### 3.3 数据库、账号与备份

| 权限 ID | User | Administrator | 保护策略 |
| --- | --- | --- | --- |
| `PERM-DATABASE-READ` | 否 | 是 | 不返回完整凭据 |
| `PERM-DATABASE-LIFECYCLE` | 否 | 是 | 停止/重启二次确认 |
| `PERM-DATABASE-CREATE` | 否 | 是 | 参数化引擎适配器 |
| `PERM-DATABASE-DELETE` | 否 | 是 | 二次确认；系统数据库拒绝 |
| `PERM-DB-PRINCIPAL-MANAGE` | 否 | 是 | 禁止普通界面授予服务器超级管理员 |
| `PERM-DB-PERMISSION-MANAGE` | 否 | 是 | 仅引擎声明的权限模板 |
| `PERM-DB-CREDENTIAL-ROTATE` | 否 | 是 | Secret 只展示一次，不进审计 |
| `PERM-DB-CONNECTION-TERMINATE` | 否 | 是 | 系统和维护连接拒绝 |
| `PERM-BACKUP-READ` | 否 | 是 | 备份路径仅显示批准目录内相对信息 |
| `PERM-BACKUP-RUN` | 否 | 是 | 资源锁、容量检查、异步任务 |
| `PERM-BACKUP-POLICY-MANAGE` | 否 | 是 | 目标目录来自批准列表 |

数据库恢复已经纳入 P2-08，不再受旧 `HOLD` 排除；专用权限/计划/目标覆盖确认与安全实现完成前仍不得注册可调用恢复入口，不能借通用备份权限绕过恢复边界。

### 3.4 应用、主机与平台

| 权限 ID | User | Administrator | 保护策略 |
| --- | --- | --- | --- |
| `PERM-APPLICATION-READ` | 仅公共入口 | 是 | 普通用户不见安装配置 |
| `PERM-APPLICATION-INSTALL` | 否 | 是 | 现有模板、计划哈希、异步任务 |
| `PERM-APPLICATION-LIFECYCLE` | 否 | 是 | 停止/重启二次确认 |
| `PERM-APPLICATION-UPDATE` | 否 | 是 | 备份、维护窗口、失败回滚 |
| `PERM-APPLICATION-UNINSTALL` | 否 | 是 | 二次确认，明确卷保留策略 |
| `PERM-SERVICE-READ` | 否 | 是 | 普通用户只通过首页门户访问已发布入口 |
| `PERM-HOST-READ` | 否 | 是 | IP、设备、日志仅管理员 |
| `PERM-HOST-PROCESS-READ` | 否 | 是 | 列表/详情只读；不暴露命令行、环境变量或可执行路径；无结束进程动作 |
| `PERM-SYSTEMD-MANAGE` | 否 | 是 | 仅白名单 unit |
| `PERM-SYSTEM-UPDATE` | 否 | 是 | 普通更新，不自动重启 |
| `PERM-HOST-REBOOT` | 否 | 是 | 二次确认、任务排空、无关机能力 |
| `PERM-PLATFORM-DIAGNOSE` | 否 | 是 | 脱敏输出 |
| `PERM-PLATFORM-UPDATE` | 否 | 是 | 核心维护流程和回滚 |
| `PERM-CONFIG-REPOSITORY` | 否 | 是 | 批准仓库/路径、敏感检查、固定 Git 参数 |

### 3.5 任务、计划、告警与身份

| 权限 ID | User | Administrator | 说明 |
| --- | --- | --- | --- |
| `PERM-JOB-READ` | 否 | 是 | 普通用户门户操作不产生可见后台任务 |
| `PERM-JOB-CANCEL` | 否 | 是 | 仅可取消阶段 |
| `PERM-SCHEDULE-MANAGE` | 否 | 是 | 仅预定义任务类型 |
| `PERM-AUDIT-READ` | 否 | 是 | P1 支持导出 |
| `PERM-ALERT-MANAGE` | 否 | 是 | 查询、确认、静默和历史 |
| `PERM-IDENTITY-MANAGE` | 否 | 是 | 通过 Authentik API，不保存本地密码 |
| `PERM-SSO-MANAGE` | 否 | 是 | 管理批准的 Provider/应用 |
| `PERM-SETTINGS-MANAGE` | 否 | 是 | Secret 只显示配置状态 |

## 4. 字段级可见性

| 数据 | User | Administrator | 日志/审计 |
| --- | --- | --- | --- |
| 平台在线/异常/维护状态 | 可见 | 可见 | 可记录状态变化 |
| 资源数量 | 不返回 | 可见 | 聚合记录 |
| CPU/内存/磁盘/网络原始指标 | 不返回 | 可见 | 不记录逐样本日志 |
| 主机 IP、内核、设备和挂载 | 不返回 | 可见 | 错误中脱敏路径 |
| 容器名、镜像、网络、日志 | 不返回 | 可见 | 环境变量值脱敏 |
| 数据库名、账号和连接 | 不返回 | 可见 | 密码永不记录 |
| 个人门户 | 仅本人 | 本人；公共项可管理 | 记录变更，不记录访问历史默认值 |
| Authentik 姓名/邮箱 | 当前用户可见本人 | 按身份页面需要显示 | 不复制成本地资料表 |
| Secret、Token、私钥、产品密钥 | 不返回 | 仅配置状态或一次性交付 | 禁止记录 |

DTO 必须按权限构建，不得先序列化完整对象再让前端隐藏字段。

## 5. 资源保护级别

| 级别 | 示例 | 普通管理 API | 允许流程 |
| --- | --- | --- | --- |
| `ControlPlane` | WhaleDeck Gateway/API/Worker、Agent、宿主机稳定入口 | 禁止停止、删除、重建、普通自动更新 | 平台维护流程 |
| `IdentityCore` | Authentik Server/Worker 及其关键依赖 | 禁止从普通容器页破坏 | 专用应用维护流程 |
| `CriticalData` | PostgreSQL、Valkey、SQL Server、MariaDB、MongoDB 数据实例 | 禁止删除卷/绕过备份；允许数据库页面受控生命周期 | 数据库管理流程 |
| `Managed` | 普通应用和容器 | 按管理员权限操作 | 容器/应用流程 |

保护状态来自宿主机资源注册表和平台标签双重判断。建议标签为 `io.whaledeck.protected=true`，但管理员删除标签不能绕过注册表保护。`autoupdate=true` 不能覆盖保护级别。

## 6. 确认与执行等级

| 等级 | 示例 | UI | 服务端 |
| --- | --- | --- | --- |
| `L0` | 查询 | 无确认 | 权限和字段裁剪 |
| `L1` | 创建门户、启动容器、立即备份 | 明确成功/失败 | 幂等、审计 |
| `L2` | 停止/重启、应用更新、密码轮换 | 二次确认并展示影响 | 资源锁、审计、可回滚信息 |
| `L3` | 删除、Docker 设置、主机重启、平台更新、配置推送 | 二次确认、计划差异和回退方案 | 短时计划哈希、Agent 能力、持久任务、完整审计 |

二次确认不等于多人审批。首期不实现审批流或单独审批角色。

## 7. 历史 `HOLD` 权限门禁（新版已解除）

2026-10-13 之前以上能力不注册处理器；新版按完整目标实现专用权限。新增开发空间按 `PERM-DEV-*` 显式委派，不把普通用户放宽为管理员。仅保留命名空间/设计注释仍不能使 API、菜单或 Agent RPC 可访问，须待对应服务端授权与安全契约实现。

## 8. 消息中心（站内已签收，新快照与外部投递待签收）

| 操作 | 匿名 | 普通用户 | 当前管理员 |
| --- | --- | --- | --- |
| 消息列表/摘要 | 拒绝 | 本人 Subject 消息 | 本人 Subject 消息 + 管理员广播 |
| 单条/快照已读 | 拒绝 | 仅本人可见消息的本人读状态 | 仅本人读状态，不影响其他管理员 |
| 管理资源详情 | 拒绝 | 无管理跳转 | 仍由目标端点再次授权 |
| 任意发送/编辑事实 | 无入口 | 无入口 | 无入口 |
| 渠道/路由元数据及投递记录 | 拒绝 | 拒绝 | `/notifications/manage` 服务层再次校验 |

配置写入必须 CSRF、Origin、UUID 幂等键、二次确认和预期版本；凭据值及其引用不返回客户端。路由变化提升父渠道版本并作明确影响提示；历史投递阻止渠道删除。见 [通知配置契约](qa/NOTIFICATION_MANAGEMENT.md)。这些端点不能任意发送消息。

身份由服务端 Authentik 目录解析，不使用请求体角色。越权或过期 ID 与不存在 ID 统一 404；退出/降权清空前端，失效摘要不显示假零，未知/晚到响应不补回私有数据。详见 [消息中心](NOTIFICATIONS.md)。

## 2026-10-27 容器历史内容恢复权限

历史和恢复五路API仅当前Authentik管理员，服务额外检查原BFF登录存活；普通/匿名拒绝由HTTP集成覆盖，真实正常管理员全链已通过，更多真人拒绝/中断门禁继续。计划与确认绑定原subject/login、当前CID/原始纳秒instance和目标版本、完整来源捕获摘要。恢复专用状态/取消仅原登录；另一登录不可借原计划重放。现任管理员只能走已有任务取消或Unknown接管流程，不伪造原登录。

API/Worker只访问UDS和短时签名，minor42及history/source能力必需；Worker接收前、接收中、Ready前、发布前复核权限/取消/租约。来源必须经正常RPC EOF全验证，浏览器不能提供恢复内容，通用任务重试拒绝。核心/敏感路径/别名与实例保护继续由Agent/Root复核。

2026-10-27：允许同容器其他路径内容恢复，来源读取权限不扩大至其他CID。新目标仍执行原路径/当前实例/核心/敏感/链接与目标版本保护。实际普通OIDC登录对历史、恢复计划/登记/状态/取消均403，匿名历史401；原登录归属和进行中撤权/重启更广组合继续。

## 容器复制权限（2026-10-28 候选，实际身份验收待完成）

| 入口 | 当前身份要求 | 原身份/其他约束 |
| --- | --- | --- |
| 登记预检、按 ID/key 查询、确认、取消 | 当前 Authentik 管理员且登录有效 | 原 subject + login；容器/命令/计划不变；确认必须显式、未过期且版本匹配 |
| 后台扫描/Apply | 原用户仍为管理员，原登录有效 | 每6秒及最终等待后复核，期限与租约有效；发布保护先持久化，再签原执行 |
| 后台 Inspect/Discard 对账 | 可信 Worker 的原绑定 | 只观察/封闭原 ID；原用户撤权不抹去历史结果，也不授予新 Apply |
| Unknown 元数据/接管 | 当前管理员且登录有效，可与原用户不同 | 显式二次确认 + 并发版本 + 原 Root 永久栅栏；保留原 actor/owner/意图及可能存在的私有内容 |

普通用户不能调用上述管理员 API；匿名请求遵循现有 API 401 规则。Cookie 写请求保留全局 CSRF/Origin 及唯一幂等键。
当前已验证业务/模型/SQL，尚未把这些检查声明为本批真实身份网页验收；见 [边界及证据](qa/CONTAINER_COPY_PERSISTENCE.md)。
