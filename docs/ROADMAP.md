# WhaleDeck 分阶段开发任务

## 当前网站与证书工作

本机信任与吊销缓存检查已接入只读 API 和页面，源码测试通过，新版尚未实装。完整 CRL 的签名与撤销状态核验已通过组件测试。接下来接入受控网络获取和整条路径检查，再完成 ACME、续期、提醒及对应发布包验证。全部任务仍按[最新目标](GOAL_P0_P5.md)执行；当前结果见[开发进度](PROGRESS_ESTIMATE.md)和[证书链检查](qa/WEBSITE_CERTIFICATE_CHAIN_CHECK.md)。

## 历史实施记录

2026-11-09 退役语义政策候选3c3bb53c通过：深层Archive/Purge/Source命令/计划、1至3650天捕获期限、全部嵌套事实与新inode设备/属性、上下文job及三代新ID约束；精确20键原生计划和9键nullable回执拒绝重复/未知/有损值。57新政策/112联合、全量Unit6024零跳过、NET10构建/14CI合同/8范围通过，独立只读复核无阻断项。首轮夹具设备不符1失败已修正新夹具不放宽政策；4文件核验摘要封存。原老化来源独立重核未到期/未执行，原冻结代码/claim/HDD保持，无RPC/安装/新能力广告；前批待推文档已补推。本批新CI待终态，继续RPC/native/Gateway、自然到期与永久业务/59项，17项移出不算完成。[请求政策与原生格式](qa/CONTAINER_FILE_RECYCLING_RETIREMENT_POLICY.md)。

2026-11-09 退役能力验证器候选2de34c2d已验证：独立5方法HMAC/60秒/规范nonce和并发单次消费，通用健康后缀前拒绝新前缀；Unary从实际protobuf正文重算hash、核对描述符并拒绝未知字段，三stream拒绝且不耗nonce。29新能力/联合55合同、全量能力677及Unit5967零跳过、NET10构建/14CI合同/8范围通过，独立只读复核无阻断项；首轮测试泛型CS0411修正后通过。5文件核验摘要封存，原老化来源干净环境仍未到期/未执行、原冻结代码/claim/HDD保持，无RPC注册/广告/安装。继续计划政策/Gateway/gRPC-native适配及标准版本/安装、自然到期/永久业务和59项，17项移出不算完成。[能力验证与正文绑定边界](qa/CONTAINER_FILE_RECYCLING_RETIREMENT_CAPABILITY.md)。

2026-11-09 退役C#合同准备bcfef6c0已验证：独立protobuf消息/原生20键投影、完整内容与上下文哈希及独立HMAC域、major1+minor60+专属能力门禁、回执null/false/true不归一；不扩展原ArchiveCopy类型、不声明/注册RPC或广告能力，运行仍59。26新合同/归档288回归、全量Unit5938零跳过及NET10构建、14CI合同/8范围通过，独立只读复核无阻断项。构建后原老化来源干净环境重核仍未到期/未执行，无原冻结闭包、策略/claim/HDD/实例变更；6文件证据封存。实际验证器/Gateway/适配与安装、自然到期正向及永久业务/其余59项仍待，17项移出不算完成。[退役合同准备与边界](qa/CONTAINER_FILE_RECYCLING_RETIREMENT_CONTRACTS.md)。

2026-11-09 显式老化退役验收入口候选412e94aa及独立物理采集器完成准备：默认观察，显式开关与新鲜到期双门禁，唯一Apply、独立before/after/current及精确全局差异；异常保留现场不重试清理。复核目录身份缺口已补采集前后双重dev/inode，9专项/795回收root零跳过、14CI合同/8范围/3编译通过。真实显式开关仍NotDue/未执行，另独立采集197HDD条目、Reserved/Available通过；原来源/策略/claim/备份/业务不变，无新增历史。12审计文件分两包封存；真实正向/删除后分支仍待2026-11-10 10:00:02.252+08:00后单独验收，不把准备等同完成。协议安装/永久业务与全部59项继续，17项移出不算完成。[显式入口与独立采集](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_EXPLICIT_ACCEPTANCE.md)。

2026-11-09 新增1fd74789退役完成证据纯关联候选，要求独立执行前完整快照、新鲜到期计划、Reserved至Completed/Retired、精确单个HDD.data缺席和原metadata/其他HDD/claim/命名空间保持及Retired回读；不含执行入口。8新专项使用真实临时unlink/证书和测试时钟，786回收root零跳过/14CI合同/2编译通过，独立只读复核无阻断项。原老化来源干净环境重核仍未到期、未执行、无自动删除，最早2026-11-10 10:00:02.252+08:00；未改其策略/冻结证据，未增HDD历史。正向自然到期仍待独立采集、受控执行及物理证据，协议安装/永久业务与59项继续，17项移出不算完成。[完成证据契约与边界](qa/CONTAINER_FILE_RECYCLING_RETIREMENT_COMPLETION_PROOF.md)。

2026-11-09 原老化来源重核仍未到期，未执行/未自动删除。新增cf6e722a只读就绪门禁：先独立观察，再从原冻结宿主代码以真实ContainerRoot和已有锁生成当前计划，前后独立观察保持；真实结果NotDue，原证据不改写，单独6文件审计封存。7专项/778回收root零跳过、14CI合同/2编译通过；最早2026-11-10 10:00:02.252+08:00后再只读重核，Ready诊断也不授予删除权。实际退役/终态/自然到期与永久业务及其余59项仍待，17项移出不算完成。[就绪检查与证据](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_READINESS.md)。

2026-11-09 自然老化准备已实机通过：a0dbf814补独立Root观察器Git配置与真实干净环境回归，18专项/771回收root零跳过、8范围/14CI合同通过。新1天保留来源与48小时有限惰性容器已建立，独立源码/live/Root/claim/HDD/业务及env-i观察通过；最早到期2026-11-10 10:00:02.252+08:00，目前未到期/未执行/无自动删除，夹具保留。195文件/152源码封存，原保护/业务和f318保持，仅HDD195至197本来源两历史；旧30天策略和历史时间不改，已完成短时流程不重放。补发此前3条pending成功；新CI待终态，正向自然到期/HDD退役、协议安装/永久业务页面及其余59项仍待，17项移出不算完成。[老化准备与续跑](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_AGING.md)。

2026-11-07 HDD退役终态格式/只读分类候选d5a3c360已分项验收：版本2证书绑定到期executionPlan、精确unlinkedIdentity和原归档链；Retired须终态/marker/原claim/存储与数据缺席完整join，缺失/损坏不推断退役，旧恢复仍强制验证字节。18新专项/708回收root零跳过、8范围/14 CI合同/7编译通过，终态正向仅临时证书/时钟夹具。全新容器/当前HDD在未预留、预留、释放及QA副本移除后4点均Available且只读，live-final/第三次独立与准确收尾通过，192证据/146冻结源码封存；原78/29/65/46业务活动0、Root202/恢复95/目录102/purge90/archive48、2346保护/11核心/21模块/f318保持，仅HDD187至189本来源两历史。前批两CI各12路success，新CI待终态；未写真实终态/未删HDD/未安装RPC或真人整链，继续实际执行与证书提交/中断恢复/自然到期、业务页面和59项，17项移出不算完成。整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[终态格式与读取兼容边界](qa/CONTAINER_FILE_RECYCLING_RETIRED_HISTORY.md)。

2026-11-07 HDD退役独立预留围栏a5829de4已分项实机验证：到期前仅登记Reserved/执行恒false，独立Root日志和source marker保留Released墓碑；固定锁序下丢index由活动日志继续保护，Unknown不重放，原归档claim/HDD不改。21专项含5真实SIGKILL/marker目录fsync故障和独立join、690回收root零跳过/8范围/14 CI合同/5编译通过；全新容器/HDD完成A预留→竞争拒绝→取消→B接手→旧A晚到不改B→B取消8回执，live-final/第三次独立及准确收尾通过，186证据/144冻结源码封存。完整archive基线及四表78/29/65/46全行保持、活动0，Root202/恢复95/目录102/purge90/archive48、2346保护/11核心/21模块/f318保持，仅本来源HDD185至187两文件；无安装/实际退役/RPC/真人页面/生产策略。本批新CI待终态，前两批各12路success；继续实际退役墓碑/恢复/兼容读取、协议安装与业务页面、维护/大文件及59项，17项移出不算完成。整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[预留/取消实机与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RETIREMENT_FENCES.md)。

2026-11-07 HDD归档留存只读预检候选73ef4f9f与验证修正b90fe893已分项验证：显式捕获年龄1至3650天，完整Completed/purge/source/marker/claim/HDD与实际副本绑定，仅既有锁且不调和写入；16专项/669回收root零跳过、8范围/14 CI合同/4编译通过。首轮二进制误用JSON快照失败已保留并独立准确收尾；全新资源在真实时钟下验证未到期和收尾后binding失效均无退役资格，前后快照、live-final/第三次独立HDD读取通过，正向到期仍仅测试时钟。170成功文件/136冻结源码、156失败与97收尾及补充保护封存；原78/29/65/46业务活动0、Root202/恢复95/目录102/purge90/archive48、2346保护/11核心/21模块/f318保持，本轮两来源仅HDD181至185四份历史。前批两CI各12路success，新CI待终态；尚无安装/RPC/实际退役/永久策略页面，继续持久化退役、真实到期与故障、维护/大文件及59项，17项移出不算完成。整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[候选、实盘分项与原失败](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RETENTION_PREFLIGHT.md)。

2026-11-07归档留存边界已补验：7ce9839d新增6项真实临时I/O/降权替换测试，完整653回收root零跳过、8范围/14 CI合同/4编译通过；Completed同源新ID与新plan在副本存活及QA收尾后均拒绝，claim/历史/HDD保持，全新容器和当前HDD的live-final/第三次独立重读及准确收尾通过。拟议空stage自动清理存在可写父目录替换竞态，已封存撤回、未提交或安装，不把复制成功当成清理授权。165成功文件/134冻结源码、2撤回记录另加manifest封存；生产78/29/65/46活动0、Root202/恢复95/目录102/purge90/archive48保持，HDD179至181仅本轮两文件，2346保护/11核心/21模块/f318保持。前两批准确CI各12路success，新CI待终态；安全退役/来源复用、HDD期限与留存管理、维护/大文件及59项继续，17项移出不算完成。整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[留存门禁、撤回原因与实盘边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RETENTION_BOUNDARY.md)。

2026-11-07归档同源拒绝/跨容器目录延期与原意图成功续跑已全新资源实机签收：61faea6c冻结147源码，新key同源API409且零新意图Job/原Ready全行DTO版本不变；Publishing原pending完整目标/空stage/8FD后取消，helper3.146139秒退出Unknown。不同Subject管理员真实UI登记另一容器目录，4自然延期版本2/4/6/8，15类仅archive DB barrier=1/其它及路径锁0，原Root/claim/目标/HDD保持；Inspect空lock原身份验证，不当执行journal。暂不处置后0 ACK/2目录管理写，四样本通过后唯一ACK/Outbox2至0，原目录同ID在ACK后4.209954秒首次开始并Succeeded，native claim仍保留；实际目录/inode/签名版本/UI/19字段Jobs/双端退出/权限拒绝和两夹具精确收尾、live-final/第三次当前核验通过。250成功证据/14真图、153准备文件封存，647回收root零跳过/8范围/14 CI合同/语法通过；此前两轮失败及API-only收尾保留，不追认。当前78/29/65/46活动0、Root-HDD202/179/恢复95/目录102/purge90/archive48，旧目录行/历史/旧业务/2346保护/11核心/21模块/f318保持，无产品部署。新CI、claim/留存/维护/大文件及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[真实整链与原失败](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_CROSS_DIRECTORY.md)。

2026-11-07归档来源/跨目录候选已补齐并执行两轮：首轮a06ec39a卡在拒绝包协调，Ready自然Expired且无执行Root，仅精确停止原Node/清理两夹具；58e87144有界真实API拒绝同源新key409、零新意图/Job和原Ready DTO/SQL保持已实机通过，随后Publishing→Unknown/新admin真实目录登记，但采样误将Inspect创建的空lock视作执行，整链失败，4次退避/Succeeded未签。失败197/224文件保留；第一轮9文件准确收尾、第二轮唯一API ACK后目录Failed/Aborted而非成功，174文件精确双夹具收尾/当前SQL-HDD验证通过，Root/claim/HDD和旧目录历史保持。c7eee03e仅修正空Inspect锁模型：原身份/权限/单link/空文件及样本间同inode，不放宽目标/journal/root_started缺席；647回收root零跳过/11专项/8范围/14 CI合同通过，须全新资源完整复验。当前77/29/63/44活动0、Root-HDD199/177/恢复94/目录100/purge88/archive46，2346保护/11核心/21模块/f318保持。新CI、实际目录释放续跑/留存/维护及59项继续；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[候选、两次失败与安全收尾](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_CROSS_DIRECTORY.md)。

2026-11-07发布后正常退出/Unknown/不同管理员唯一ACK整链已在全新资源实机签收：181418e1冻结161源码，Publishing完整pending新目标/空stage与原8FD证明后，实际BFF navigation POST时原pidfd活，helper3.279684秒在原cut lease前退出，Unknown审计在请求后。原会话401/hints清空、不同Subject新context9旧引用404、19字段实际Jobs、暂不处置0写后唯一ACK/Outbox1至0，复制null/Root/claim/目标/HDD保持；两次真实双端退出均实际观察RP回调，精确QA收尾及live-final/第三次当前核验通过。首轮880695c5双端会话已清但未回WhaleDeck登录页，226失败文件/8真图与188 API-only收尾文件保留，不追认；验证器现先等顶层RP回调再读共享Cookie身份API，阻止暂态login/iframe替代回调，不手动跳转/不放宽断言，原失败单一根因未证实。636回收root零跳过/11退出+3顺序专项/8范围/14 CI合同通过，成功268证据/13真图、166修正准备文件。累计75/29/59/40活动0、Root-HDD193/173/恢复93/目录98/purge84/archive44，2346保护/11核心/21模块/f318及旧业务保持，无产品或配置发布。上批bccc精确CI12项success，新CI终态、来源/留存/维护/大文件及59项继续；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[写后退出实机、原失败与观察修正](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_LOGOUT.md)。

2026-11-07归档发布后移组/账号停用两项实时撤权已用全新资源实机签收：bccc2800各冻结163源码，Root Publishing/完整pending新目标/空stage与原八FD证明后，仅变更生成身份并另GET确认，确认前后原pidfd仍活，helper2.934361/3.066386秒在原cut lease前退出，execution期限远于10分钟，Unknown审计晚于撤权确认。原owner取消/退出0，forbidden(admin=false)/login页及hints清空、不同Subject恢复管理员9旧引用404；Unknown/Running/1 Outbox→暂不处置0写后唯一ACK/Acknowledged/Failed/0 Outbox，复制null/Root/claim/目标/HDD保持。19字段实际Jobs、恢复管理员双端退出/9普通5匿名、准确QA收尾及各live-final/第三次当前核验通过。两批各258实机证据/13和12真图、170准备文件，622回收root零跳过/11专项/8范围/14 CI合同/编译通过；静态inspect误拒和元数据固定措辞已修正，未放宽范围或安全证明。累计73/29/55/36活动0、Root-HDD187/169/恢复91/目录98/purge80/archive40，旧业务/11核心/2346保护/21模块/f318保持，无服务控制或部署。新CI终态、写后退出/来源/留存/维护/大文件及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[两项撤权实机与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_REVOCATION.md)。

2026-11-07发布后Worker强杀/自然lease与Agent重启两项已用全新资源实机签收：冻结0239dd98各154源码，Root Publishing但目标已为pending新inode/空stage、原八FD/pidfd证明后故障，helper0.108151/0.014266秒退出；Worker自然84.614619秒/40完整到期前样本且Unknown审计在expiry后，Agent PID变化/维护PID保持/153样本全200-Ready。无目标cancel/提前logout，Unknown/Running/1 Outbox→不同管理员暂不处置0写后唯一ACK/Acknowledged/Failed/0 Outbox，复制null/Root/claim/HDD及原目标保持；19字段实际Jobs/两次双端退出/9普通5匿名/准确QA收尾及每轮live-final/第三次当前读取通过。Worker after=Agent before，最终71/29/51/32活动0、Root-HDD181/165/恢复89/目录98/purge76/archive36；旧业务/2346保护/21模块/f318保持，仅对应固定服务变化。262/260成功证据各12真图、161准备文件封存；本轮611回收root零跳过/8范围/14 CI合同/Node语法通过。旧退出及收尾失败原件保留，不签认证根因或全局维护连续性；新CI完整终态、余写后身份/来源/留存/大文件与59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[两项实机与原失败边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_RESTARTS.md)。

2026-11-07发布后重启候选9266669e已实机取得Worker故障/自然lease分项：原八FD/Publishing新目标与空stage证明，helper0.106317秒退出，84.247614秒/40到期前完整目标/claim/HDD样本后Unknown；但normal-owner-logout失败，整链未签、Agent未执行。原226文件/8真图保留；首版API收尾唯一ACK已成功，因停止夹具bindingCurrent false→null被过严证明拒绝，132文件另封存。a5a4002f仅固定双seal续收尾，零新增ACK/Apply/登录，专用核该唯一绑定观察、独立live后持三锁/FD/发布后父版本准确清理；Root/claim/HDD保留、final/第三次当前核验通过，原gate仍失败。最终611回收root零跳过/11重启+5收尾专项/8范围/14 CI合同/编译通过，164观察准备文件/161冻结源码。69/29/47/28活动0、Root-HDD175/161/恢复87/目录98/purge72/archive32，原基线仅固定Worker变化/旧业务/2346保护/21模块/f318保持。退出安全诊断候选待全新资源复验，不签认证根因、新CI或完整矩阵；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持。[原失败、准确收尾与续跑点](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_RESTARTS.md)。

2026-11-07归档命名空间发布后取消→Unknown→不同管理员ACK已用全新资源实机通过：QA 234bc495冻结146源码，Root仍Publishing/发布回执空但目标为原pending新inode、stage空，原八FD/pidfd核对后可见页面取消，helper3.221993秒退出。Unknown/Running/保护/2 Outbox→暂不处置0写→唯一ACK/Acknowledged/Failed/0 Outbox，复制null/Root Unknown/claim/原目标/HDD保持，19字段实际Jobs/双端退出/9普通5匿名拒绝通过。独立live后仅QA持原三锁/FD/完整快照及发布后父版本移除本轮目标和空stage；准确夹具收尾、final和第三次当前HDD重读通过。232实机证据/12真图、149准备文件，595回收root零跳过/19新专项/8范围/14 CI合同/语法通过；初版拒绝测试漏列NotADirectoryError已修正测试，未放宽保护。68/29/45/26活动0、Root-HDD172/159/恢复86/目录98/purge70/archive30，旧业务/2346保护/11核心/21模块/f318保持。仅签本组合，不签目录fsync或历史Completed；新CI终态、余矩阵/长期策略/维护/稳定性及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[真实发布后Unknown与处置边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_UNKNOWN.md)。

2026-11-07归档发布后/完成回执前切点候选783114bd已验证：Root Publishing且实际目标=pending/output新inode、stage空，原8FD/pidfd/Invocation及来源/claim/当前HDD完整证明；发布前Publishing反例拒绝，ctime非回退/元数据/hash关联，不能据此签parent fsync或Published/Completed持久回执。14专项含临时真实NOREPLACE/Unknown不重放及自有子进程，576回收root零跳过/8范围/14 CI合同/编译通过。124证据含118冻结验证源码，当前双基线/上批Prepared Agent最终基线及67/29/43/24业务hash保持、活动0，Root-HDD169/157/恢复85/目录98/purge68/archive28，2346保护/11核心/21模块/f318保持。仅候选无安装态信号/业务，真实发布后Unknown/目标收尾及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[发布后候选与持久化边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PUBLISHED_CUT.md)。

2026-11-07归档Prepared写后Worker强杀/自然lease与Agent重启Unknown/不同管理员ACK两项实机通过：64ac7caa各冻结149源码，原helper0.124386/0.012103秒退出；Worker同ID/image恢复、原lease86.697693秒/41完整到期前stage/claim/HDD样本，Unknown审计在expiry后；Agent仅实例变/维护PID保持/152采样全200-Ready，不强求其lease到期。无目标cancel/logout，Unknown/Running/1 Outbox→唯一ACK/Acknowledged/Failed/0 Outbox，复制null/Root Unknown/claim/HDD保持；19字段实际Jobs/权限拒绝、准确QA stage收尾及每轮live-final/第三次当前读取通过。242/239实机证据及各12真图、151准备文件；562回收root零跳过/9新专项/8范围/14 CI合同/语法通过。旧业务/2346保护/21模块/f318保持，仅限定Worker启动/Agent PID变化；67/29/43/24活动0、Root-HDD169/157/恢复85/目录98/purge68/archive28。上批fe CI12路success，新CI/余矩阵/发布Unknown/长期策略/维护/稳定性与59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[写后重启两项与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PREPARED_RESTARTS.md)。

2026-11-07归档Prepared写后中断/Unknown/null及不同管理员ACK真实整链通过：fe2063a1冻结143源码，八FD/原pidfd证明完整暂存新inode尚未发布，页面中断后原helper5.830486秒退出；Unknown/Running/保护/2 Outbox，另一Subject暂不处置0写后唯一ACK，Acknowledged/Failed/0 Outbox但Root Unknown/claim/复制null不改，19字段实际Jobs/双端退出/9普通5匿名通过。独立live后仅QA持三原operation锁和FD证明移除本轮stage，HDD/Root/claim保留、准确夹具收尾及final/第三次当前读取通过；非通用产品cleanup/非原子inode条件删除。228实机证据/12真图、146准备文件，553回收root零跳过/14专项/8范围/14 CI合同/语法通过，初版语法/测试错误修正事实保留。65/29/39/20活动0、Root-HDD163/153/恢复83/目录98/purge64/archive24，旧业务/2346保护/11核心/21模块/f318保持。新CI及余写后/发布Unknown/长期策略/维护/稳定性和59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[真实写后Unknown与处置边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PREPARED_UNKNOWN.md)。

2026-11-07归档Prepared写后/发布前切点候选dd6ec60e已验证：原五FD加父目录/stage/output共八个互异实际身份、原pidfd/Invocation，Prepared完整字节/属性/新inode和未发布、父版本与source/purge/marker/claim证明；越界/停后失败只终止绑定原进程不CONT、不重放。13专项含真实临时fsync/Unknown不重写及自有子进程，539回收root零跳过/8范围/14 CI合同/语法通过，123证据含117冻结验证源码封存。当前双基线及上批Agent最终基线/四类业务hash一致，64/29/37/18活动0、Root-HDD160/151/恢复82/目录98/purge62/archive22，f318/21模块/2346保护/11核心保持。仅候选，无安装态信号/业务写入；真实写后Unknown/处置/暂存收尾及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[Prepared候选与真实验收边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PREPARED_CUT.md)。

2026-11-07归档Reserved Worker强杀/自然租约与Agent重启均实机通过：修正b997ba6e各冻结141源码，原helper0.112996/0.010755秒退出；Worker同ID/image恢复、原lease真实等待86.478219秒/41到期前完整样本，Agent仅实例变/维护152采样全200-Ready且维护PID保持。原ID Failed/INTERRUPTED-Aborted/未复制，双ID取消审计0、实际19字段Jobs/9普通5匿名/双退出9旧引用隔离、准确收尾及各live-final/第三次当前读取通过。232/229成功证据及各12真图，首轮独立核验误用取消审计=1失败与另行安全收尾226文件保留，未改业务或重放。最终526回收root零跳过/12专项/8范围/14 CI合同/语法通过。旧业务/2346保护/21模块/f318保持，限定Worker启动/Agent PID变化；64/29/37/18活动0，Root-HDD160/151/恢复82/目录98/purge62/archive22。上批088 CI12路success，新CI/写后Unknown/长期策略/维护/大文件稳定性与59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[重启、自然租约与失败原件](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RESTARTS.md)。

2026-11-07归档Reserved实时移组及账号停用两项实机通过：08873d58各冻结142源码，原helper在变更前/权威确认后仍活、5.221454/5.303301秒退出，远离自然期限；目标取消时间/审计及owner logout为0，Canceled/Aborted/未复制，失权页面与三类hints清空、不同Subject管理员只读/9旧引用404/19字段Jobs、各9普通5匿名拒绝及准确收尾/live-final/各第三次当前重读通过。236/235实机证据及13/12真图、144准备文件封存，514回收root零跳过/10新专项/8范围/14 CI合同/语法通过。旧业务/2346保护/11核心/21模块/f318d9ab保持，只增到61/29/31/12活动0，Root-HDD151/145/恢复82/目录98/purge56/archive16。新CI终态、余矩阵/长期策略/维护/大文件和退出稳定性及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[撤权两项与真实边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_REVOCATION.md)。

2026-11-07归档Reserved执行中正常退出已实机签收：06bb0087冻结138源码，实际BFF导航POST时原pidfd仍活着、5.449341秒退出，目标意图/执行Job取消时间null且双ID取消审计0；Canceled/Aborted/未复制、两条双端退出receipt/同Subject重登9旧引用404、19字段实际Jobs、9普通/5匿名拒绝、准确收尾及live/final/第三次当前HDD重读通过。240真实证据/13真图，504回收root零跳过/11新专项/8范围/14 CI合同/语法通过。首轮停在Authentik空登录页失败及SQL-derived收尾保留，未改认证或签根因修复。总59/29/27/8活动0、Root-HDD145/141/恢复82/目录98/purge52/archive12，旧业务/2346保护/11核心/21模块/f318d9ab保持。上批45ac准确CI12路success；新CI、余矩阵/长期策略/维护/大文件/退出稳定性及59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%保持，17项移出不算完成。[正常退出、原失败与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_INFLIGHT_LOGOUT.md)。

2026-11-07归档Reserved执行中取消已实机签收：45ac608a冻结134源码，五FD/原pidfd、实际SQL预留回执/Root及当前HDD数据和元数据对齐后页面取消，原helper5.556657秒退出；Canceled/Aborted/未复制、19字段实际Jobs、9普通/5匿名拒绝、双退出与9旧引用隔离、准确收尾及live/final/第三次当前重读通过。218真实证据/12真图，493回收root零跳过及最终11专项/8范围/14 CI合同/语法通过；64MiB原预检与4MiB清理页面超时均保留并安全收尾，大文件耗时问题未签。生产57/29/23/4活动0、Root-HDD139/137/恢复82/目录98/purge48/archive8，旧业务/2346保护/11核心/f318d9ab保持。上批fd0准确CI12路success；新CI、余故障/长期策略/维护和59项继续，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变，17项移出不算完成。[实机取消、失败原件与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_INFLIGHT_CANCEL.md)。

2026-11-07归档复制前切点候选fd0d4970已验证：五FD/原pidfd与Root Reserved、source/purge/marker/claim及当前HDD字节/历史元数据摘要绑定；Applying及后续拒绝，证明失败和句柄清理不恢复Apply。15专项纳入完整482回收root零跳过，8范围/14 CI合同/两文件编译通过；125证据含119冻结源码封存。当前双基线及上批最终基线/四类业务全行hash一致，54/29/19/2、活动0，f318d9ab/21安装模块/2346保护/11核心保持。仅隔离候选，无安装态信号或业务写入；真实页面执行中取消/退出与余故障、长期策略/维护/59项仍待，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[切点候选与验收边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_CUT_CANDIDATE.md)。

2026-11-07在已发布f318d9ab上冻结QA788676be，真实Authentik→可见Vue→SQL/Jobs/Worker/Agent→新inode/文件/HDD常规整链首次通过：1原回收/2清理/2归档，清理和归档各Ready取消1/正常1，独立live/final/第三次当前重读及准确收尾通过；9普通/5匿名拒绝、归档登出401/新登录原引用404、19字段实际Jobs核对。unit e48d42b3 success/0，206.739秒；198实机证据/128冻结源码/12真图及14准备文件/6源码封存；14专项/467回收root零跳过/8范围/14 CI合同和语法通过。旧业务/2346保护/11核心保持，仅本轮新增到54回收29恢复19清理2归档/活动0，Root-HDD133/133、恢复82/目录98/purge44/archive6；源与HDD同device，不签跨物理盘灾备。只签常规和Ready取消，后续故障/来源/claim-暂存/重复来源/留存/维护及59项继续，已完成写入不重放，17移出不算完成；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[真实整链与实际范围](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_REAL_UI.md)。

2026-11-07归档产品f318d9ab准确CI42277124968固定12路全success；第3分片和本机完整复核均147通过。标准维护更新f820a07d成功并完成实际六组件/HTTP/host映射及生产迁移20261106175807验收（21 CHECK/3FK/8索引/16围栏/guard与来源保护各1）。2346保护/旧Root-HDD、53回收29恢复17清理全行hash、8数据库平台保持，3应用替换；账本current f318/previous9694/pending空，user NOPASSWD保留，归档意图0/活动0。3入口/40实际HTTP依赖字节匹配、3匿名401；维护110次200采样不签瞬时连续性。43证据/3QA源码封存，8比较检查接CI/8范围/14 CI合同通过；已部署但没有真实身份业务写入，更新不重放。继续真人任务/文件/HDD整链门禁、故障/清理/维护与59项，17项移出不算完成；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[标准发布、生产保持与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RELEASE.md)。

2026-11-07归档Jobs产品f318d9ab/QA21cdeb0e已验证：19字段白名单、双来源及三执行域、预留/复制/Unknown/晚到绑定事实，事务内保存与原规划冻结接入；实际隔离PG1执行1通过/105阶段且清理确认。5912 Unit零跳过/818 Integration通过7默认原生跳过、1469前端单元、4新开发/16生产/追加8导航预览、453回收root零跳过及8范围/14 CI合同通过。标准四镜像与两宿主707文件预构建、OCI/独立build-info及SHA验证，91证据/19产品30最终源码/4图封存；真实验收工具9份精确文案断言同步，未重跑实际故障组合。生产三应用实际ID/PID、两宿主/9694af1c及53/29/17全行hash/活动0保持、归档表仍无。产品CI42277124968封存时仍运行，未部署；继续准确终态、标准覆盖与真人任务/文件/HDD整链及59项，17项移出不算完成；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[Jobs、实际PG与预构建边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_JOB_RESULTS.md)。

2026-11-07归档来源目录/API/Vue候选fd2c4243与前端身份加严0f7e8689已验证：成功清理及原回收双行校验、严格管理员确认/取消/Unknown处置、宽整数无损字符串、会话提示及写入互锁接入。真实隔离PG宏1执行1通过/104阶段与清理确认，UUID分页/活动排除/取消释放/成功消费排除通过；5883 Unit零跳过/818 Integration通过7默认原生跳过、1440前端单元、8新开发+26生产+加严后8生产预览、类型/lint/构建/8范围/14 CI合同通过。Node26存储冲突等原失败及修正保留，83证据/两版各25源码/4图封存。生产53/29/17全行hash/活动0和宿主PID保持、归档表仍无；未部署或签真实身份HDD整链。继续Jobs摘要、准确CI/标准部署及真人整链、故障/留存/维护与59项，17项移出不算完成；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[API/Vue、真实目录与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_API_UI.md)。

2026-11-07归档复制持久化候选f5a54c88/修正343d68b2已通过真实隔离PG：EF迁移20261106175807、21 CHECK/16围栏入口、成功清理及原回收双来源行锁/MAC、Reserved与Apply独立提交、Job/Outbox/审计回滚、租约/Unknown/取消及Worker接线验证。原生第二批1执行1通过/103阶段、exit0与临时资源清理确认；首批合成peer未清空两事实字段失败保留，约束未放宽。5875 Unit零跳过/783 Integration通过7默认原生跳过、模型1/8范围/14 CI合同通过，122证据含45首批/47最终源码封存。生产53回收29恢复17清理完整行hash/活动0、原宿主PID及9694af1c保持，归档生产表仍无；上批e4744ec6准确CI12路success。本批准确CI、管理员API/Vue/Jobs、标准部署和真人文件/HDD整链及59项继续，17项移出不算完成；整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[真实PG、原失败与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PERSISTENCE.md)。

2026-11-07归档复制内部业务候选f7c05f79已验证：独立意图/来源MAC、成功清理与原回收双记录证明、分域确认、预留/Reserved证明/Apply三入口及只观察原ID的恢复分派；历史复制inode事实不因当前绑定失效改写。74新专项、5875 Unit零跳过/782 Integration通过7默认原生跳过、585文件/453回收root零跳过、8范围/14 CI合同通过，Release构建零警告错误；CA1725及CRLF封存差异失败事实保留。404证据含388源码及2 Git原件封存；原宿主PID/运行checkout保持，新业务未接EF/DI/Worker或生产RPC。继续真实PG/migration/共享保护、Job/Outbox/审计、API/Vue/Jobs与真人整链及59项；17项移出不算完成，整项0/59、阶段0/6、工程25%–35%、酒馆/Live2D功能0%不变。[内部业务、检查与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_BUSINESS.md)。

2026-11-07归档1.59标准宿主安装与新资源签名RPC/HDD分项通过：产品3f41895b准确CI12路success，标准publish/install/validate及21安装模块核验通过；修正探针bcba2fc5完成22计划/31操作拒绝、取消及实际新inode复制，36帧、live/final/第三次独立重读和准确QA收尾通过。首批结构校验失败与处置原样保留；共享变异30专项、5801 Unit零跳过/782 Integration通过7默认原生跳过、585文件/453回收root零跳过及14 CI合同/8范围/4安装比较通过。62安装+197原失败+279新成功证据封存，53回收29恢复17清理/活动0、2346保护及11核心保持；两个宿主3f41895b，应用与运行checkout仍9694af1c。维护23采样有1次ConnectionError，不签连续性；永久归档业务/真实PG/共享保护/Worker/API/Vue/Jobs及真实身份页面、故障/留存/claim收尾与59项继续，17项移出不算完成。整项0/59、阶段0/6、粗估25%–35%、酒馆/Live2D功能0%不变。[安装态原件、失败与验收边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_AGENT.md)。

2026-11-07归档安装态父级/只读采集/独立放行候选b7670f99已验证：固定Root/claim/HDD FD与原字节join、null旧private、新inode/空stage物理证明、五ID有限增量、live34帧不关闭/最终强制36帧含收尾后历史true绑定false，清理前独立放行及parent-leaf FD核对接入。18专项/完整585文件与453回收零跳过、14 CI合同/8范围/7语法通过；初版缺失异常差异保留修正。144证据/129源码含124Python闭包封存，53回收29恢复17清理/全Root-HDD/2346保护/11核心/9694af1c保持；准确417 CI12路全success。未安装或跑新写入门禁，本批新CI、版本能力切换/标准安装/正向RPC-HDD与永久业务页面及59项继续，17项移出不算完成。[父级、独立实读与准确边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_GATE_CANDIDATE.md)。

2026-11-07归档原生探针/独立证明候选a50d72f6已自包含发布：source→purge→ArchiveCopy逐帧放行、22/31拒绝矩阵、35帧/五ID与旧事实join，15新专项通过；真实1.58在读key前拒绝且零业务帧，未安装/升能力或签正向RPC。上批53ff CI installer两个旧case截取误收archive-CHOWN失败，原日志/精确源码留存，修复后完整585文件/438回收零跳过及14 CI合同/8范围通过；编译变量冲突与采集umask失败也留存，未接受中间封存。最终178证据/148源码含112Python闭包；53回收29恢复17清理/全部Root-HDD/2346保护/11核心/9694af1c保持。本批新CI、安装态父采集器/版本切换/标准安装/正向RPC与业务页面和59项继续，17项移出不算完成。[探针、旧版拒绝与原失败](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PROBE_CANDIDATE.md)。

2026-11-06归档Agent执行/固定Root传输候选fd6a73ea及校验838345cb已验证：五动作映射/Runner、Invocation前禁正文、64KiB与Archive深度16/其余8、精确依赖缺失拒绝、三写路径与专用CHOWN、安装/后置声明接入；协议仍1.58且无新cap，未安装。5771 Unit零跳过/782 Integration通过7原生默认跳过、178 root零跳过/14 CI合同/8范围；真实systemd提取profile复验RO三组/CHOWN/无SYS_ADMIN，原/run夹具失败与精确收尾留证，44文件/14源码封存。53回收29恢复17清理/全部Root-HDD/2346保护/11核心/9694af1c保持，上批准确3af CI12路success。本批新CI、原生探针/版本切换/标准安装/正向RPC与业务页面及59项继续，17项移出不算完成。[执行适配、权限实证与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_EXECUTION_CANDIDATE.md)。

2026-11-06归档独立协议/SDK候选3b88a657已验证：五Unary/完整Protobuf与method分域HMAC、三ID/19字段计划、新inode与nullable回执、capability>=1.59门禁及异步输入冻结；服务未Map/Runner-Root传输未接/未宣告新能力或安装。5752 Unit零跳过/782 Integration通过7默认原生跳过、165 root零跳过/14 CI合同/8范围，C#与Python指纹互验。实际1.58只读沙箱SDK拒绝且归档操作0/真实key未读；99证据/16源码+52构建封存，原26夹具失败/编译和日志启动问题保留。53回收29恢复17清理及全Root/HDD/2346保护/11核心/9694af1c前后保持，上批准确d955 CI12路success。本批新CI、服务端执行/标准安装/正向RPC与业务页面及59项继续，17项移出不算完成。[协议、SDK与准确边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_RPC_SDK_CANDIDATE.md)。

2026-11-06归档复制内核d5395d51与门禁7768ab50已分项实机通过：在独立Reserved/来源claim下从实际HDD复制为新inode，原UID/GID/mode/mtime/user属性与字节匹配，NOREPLACE发布及重复不写；旧Purged来源/清理/marker/HDD保持。24专项/164关联root零跳过含9写入中断及Completed强杀、14 CI合同/8范围；全新资源存活副本独立实读、精确QA清理后独立和第三次HDD/日志重读通过。166最终证据/16宿主+117验证源码，首批成功/测试替身失败另存；53回收29恢复17清理、2346保护/11核心/生产9694af1c保持，HDD两套来源123→127。上批ad5 CI12路全success，本批新CI、协议安装/永久业务页面/故障矩阵、成功claim和暂存清理及59项继续，17项移出不算完成。[实际复制、新inode与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_COPIES.md)。

2026-11-06归档恢复独立日志/共享来源预留候选cb531a56已通过全新容器/实际HDD：新ID Reserved及同格式来源mutex阻止竞争，明确Aborted后才释放，第二ID接手时旧ID晚到不改新claim；原Purged来源/清理/marker/HDD保持，不复制或重建原件。26新专项/140关联root零跳过含5强杀切点、14 CI合同/8范围，实机/独立/第三次HDD与日志重读通过；159证据/15宿主+116验证源码封存。53回收29恢复17清理、2346保护/11核心/生产9694af1c保持，HDD仅本轮121→123；上批准确CI仍待三浏览器终态。本批新CI、实际复制/新inode发布/RPC安装/永久业务页面及其余59项继续，17项移出不算完成。[来源保护、实机与边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_FENCES.md)。

2026-11-06归档副本恢复只读预检候选60c1eae9已通过全新容器/实际HDD分项：仅Completed/Purged/unlinkConfirmed来源，已有锁/无claim、当前空位和完整归档绑定；Unknown拒绝且不调和写入。114 root零跳过/14 CI合同/8范围、原失败精确收尾及全新门禁/独立与第三次HDD重读通过，151文件封存/14宿主+114验证源码，原件未重建、复制/安装/RPC/UI均未实现。53回收29恢复17清理完整业务、2346保护/11核心及生产9694af1c保持，HDD仅两套自有来源117→121；准确03be CI12路全success。本批新CI、实际归档复制/永久业务/页面、其余故障/留存/维护连续性与59项继续，17项移出不算完成。[候选、原失败与真实边界](qa/CONTAINER_FILE_RECYCLING_ARCHIVE_PREFLIGHT.md)。

2026-11-06真正Unlinked写后Worker强杀/自然租约与Agent重启两项已实机通过：221c74b2各冻结145源码，原helper0.110948/0.012095秒退出；旧lease真实等87.070058秒/40个到期前完整样本、原token围栏与Root/marker/source字节和HDD保持，首次Unknown结果审计21:17:53.434315晚原expiry21:17:51.775678。原ID Unknown/null、一条消息/零取消，另一管理员只读/暂不处置后一次ACK，RootUnknown/SourcePurging/HDDTrashed不改；实际Jobs16字段、原Unknown页、准确fixture收尾及每项前后独立/第三次HDD重读通过，无原件重建/恢复意图。207/203条证据、各5真图，179 root零跳过/14 CI合同/8范围；只同WorkerStartedAt和AgentPID变，维护152采样全200-Ready，旧业务/2346保护保持，总53回收29恢复17清理/活动0，Root-HDD124/117/恢复80/目录98/purge34。准确CI终态及余Unknown/共享写入/留存/归档恢复/维护连续性/59项继续。[真实写后故障与审计时序](qa/CONTAINER_FILE_RECYCLING_PURGE_UNLINKED_RESTARTS.md)。

2026-11-06真正Unlinked写后实时移组/账号停用两项已实机通过：0ba57b99各冻结139源码，五FD原inode nlink0与完整字节属性证明后仅改生成QA权威身份，原pidfd在变更确认前后仍活、分别6.133427/6.231488秒退出。原用户logout/cancel0、两取消时间null/双审计0，Unknown只保留1条原执行消息；另一管理员只读/暂不处置0写后一次ACK，原Job Failed/Acknowledged但Root/marker Unknown、SourcePurging/HDDTrashed和null事实不改。真实Jobs16字段、每项前后独立与第三次HDD重读、准确空目录/fixture收尾通过，未重建原件或创建恢复意图；两批各193条证据/5真图，171 root+12身份范围零跳过/14 CI合同/8范围。旧业务/2346保护/11核心及9694af1c保持，总51回收29恢复15清理/活动0，Root-HDD118/113/恢复80/目录98/purge30。准确CI完整终态及余矩阵/留存/归档恢复/维护连续性/59项继续。[真实写后撤权及边界](qa/CONTAINER_FILE_RECYCLING_PURGE_UNLINKED_REVOCATION.md)。

2026-11-06真实Unlinked写后正常退出/Unknown及跨管理员处置已实机通过：c6d88f1a冻结135源码，五FD原inode nlink0/字节属性证明，真实BFF退出POST被观察时原pidfd仍活、6.289177秒退出；两取消时间null/审计0/页面cancel0，Unknown只保留原执行1条消息。不同管理员只读/暂不处置0写后一次ACK，原Job Failed/Acknowledged但Root/marker Unknown、Source Purging/HDD Trashed与null事实不改；实际Jobs16字段/5真图、准确空目录/fixture收尾、前后独立和第三次当前HDD重读通过，无原件重建或归档恢复。189条证据、165 root零跳过/14 CI合同/8范围；旧业务/2346保护/11核心及9694af1c保持，总49回收29恢复13清理/活动0，Root-HDD112/109/恢复80/目录98/purge26。准确CI完整终态及余矩阵/留存/归档恢复/维护连续性/59项继续。[实机及边界](qa/CONTAINER_FILE_RECYCLING_PURGE_UNLINKED_LOGOUT.md)。

2026-11-06真正Unlinked写后取消/Unknown与跨管理员处置已实机通过：16635e53冻结131源码，五FD原inode nlink0/完整字节属性与三个名称缺席，Root Removing且未durable-confirm；页面取消后原pidfd6.232066秒退出，Unknown/null/围栏及2待处置Outbox保持。原用户正常退出、不同管理员只读/暂不处置0写后一次ACK，原Job Failed/Acknowledged但Root/marker Unknown、Source Purging/HDD Trashed不改；实际Jobs16字段/5真图、准确空目录与fixture收尾、前后两独立和第三次当前HDD重读通过，不重建原件或冒充归档恢复。184条证据、159 root零跳过/14 CI合同/8范围；旧业务/2346保护/11核心与9694af1c保持，总48回收29恢复12清理/活动0，Root-HDD109/107/恢复80/目录98/purge24。准确fefa CI12项全success，本批新CI及余矩阵/留存/归档恢复/维护连续性/59项继续。[真实写后、处置与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_UNLINKED_UNKNOWN.md)。

2026-11-06清理Reserved Worker强杀/自然租约与Agent重启两项已实机通过：f9d0f302/8cf2ee15各冻结133源码，原helper分别0.112131/0.011648秒退出；旧租约真实等待84.081474秒/39次原token围栏和Root/marker/原件HDD保持，原ID Failed/INTERRUPTED-Aborted未清理、取消/故障前退出0。专用QA同inode恢复/16字段Jobs/准确清理及每项前后独立和第三次当前HDD重读通过；197/194条证据及各3真图，149 root零跳过/14 CI合同/8范围通过。Worker只同ID/image StartedAt变，Agent只实例变/维护152采样全200-Ready；旧业务/2346保护保持，总47回收29恢复11清理/活动0，Root-HDD106/105/恢复80/目录98/purge22。Worker旧stdout标签保留并修正后续标签，原弹窗即时终态未单签；准确dd8d CI12项全成功，本批新CI及余故障/归档恢复/维护连续性/59项继续。[实机、标签原件与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_RESTARTS.md)。

2026-11-06清理Reserved实时移组与账号停用两项已实机通过：04bf8d3e各冻结132源码，原pidfd在权威确认前后仍活、分别2.715745/2.746904秒退出；原用户logout/cancel0、双Job取消时间null/审计0，Canceled/Aborted且未清理。失权页/敏感引用清空、异Subject管理员只读原终态并仅新建专用恢复、同inode/16字段Jobs/准确清理及每项前后独立和第三次当前HDD重读通过。两批各190条证据/3真图、139 root+12身份范围零跳过；旧业务/2346保护/11核心及9694af1c保持，总45回收27恢复9清理/活动0，Root-HDD100/101/恢复74/目录98/purge18。旧CI浏览器时序失败与首版15/1保留，912bd27b收紧故障切点后16预览通过，仍待新CI完整终态；余故障/留存/归档恢复/维护连续性和59项继续。[实机、原失败与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_REVOCATION.md)。

2026-11-06清理Reserved执行中正常退出及同Subject新登录隔离已实机通过：7ce51c8b冻结128源码，实际BFF退出POST被观察时原pidfd仍活，2.874483秒退出；意图/执行Job取消时间null、双Job取消审计0、页面cancel POST0，Canceled/Aborted/未删除事实对应SQL/Root/HDD/16字段Jobs。两正常双端退出、3旧引用404、普通9/匿名5拒绝、同inode专用QA恢复/准确清理及前后两独立和第三次当前HDD重读通过；186条证据/3真PNG、131 root零跳过/14 CI合同/8范围通过。旧业务/2346保护/11核心及9694af1c保持，总43回收25恢复7清理/活动0，Root-HDD94/97/恢复68/目录98/purge14。仅签该组合，余故障/留存/归档恢复/维护连续性及59项继续。[实机与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_INFLIGHT_LOGOUT.md)。

2026-11-06清理执行中Reserved切点取消已用全新资源实机通过：4d25ccfc修正随机传输ID与执行ID混同，四FD/原pidfd证明后真实页面取消，3.015795秒原helper退出，Canceled/Aborted与未删除事实对应SQL/Root/HDD/16字段Jobs；专用QA恢复同inode后准确清理，前后两独立及第三次当前HDD重读通过。127冻结源码/184条成功证据/3真PNG，124 root零跳过/14 CI合同/8范围通过，三次原失败及准确处置另封存。旧业务/2346保护/11核心及9694af1c保持，总42回收24恢复6清理/活动0，Root-HDD91/95（含失败partial）/恢复65/目录98/purge12。仅签该组合，余故障、留存/归档恢复、维护连续性及59项继续。[实机、原失败与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_INFLIGHT_CANCEL.md)。

2026-11-06清理Ready正常退出/同Subject新登录隔离与自然到期组合已实机通过：a0f3f7eb冻结121源码，169次只读观察，SQL在原期限后0.186477秒Expired；原规划Job完整Ready历史/源文件HDD保持，确认/取消及清理执行入口缺席。随后仅用产品独立恢复返回原inode收尾，准确清理后HDD重新读取及第三次独立核验通过；105 root零跳过/14 CI合同/8范围、165证据/3真图封存。旧业务/11核心保持，总38回收23恢复3清理/活动0，PurgeRoot仍6。只签该组合，执行中故障、留存/归档恢复、维护连续性及59项继续。[实机与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_READY_LOGOUT.md)。

2026-11-06清理常规真实链已在9694af1c通过：11bf68fd冻结120源码，新自有容器/临时真实身份完成页面来源回收、Ready取消、最终按钮前双重父核验、实际清理和16字段Jobs；原件缺席、HDD仅状态前进/完整归档保持，准确资源清理后父/独立/第三次重新读取通过。两正常双端退出/同Subject重登5旧引用404、普通9/匿名5拒绝，97相关root零跳过/14 CI合同/8范围通过；166实机+9准备文件封存，6真图。旧业务/11核心保持，总37回收22恢复2清理/活动0，Root-HDD78/85/恢复59/目录98/purge6。仅常规链签收，完整故障、留存/归档恢复、维护连续性及59项继续。[实机与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_REAL_UI.md)。

2026-11-06清理9694af1c准确CI42182505777固定12项成功，标准更新success/0并完成生产核验：六组件/HTTP、21 CHECK/15共享围栏/2来源保护、8DB保持/3应用替换、清理意图及活动0；旧36回收22恢复和Root/HDD/2346保护按受限差异保持，774文件/14源码封存。3实际资源及3匿名401通过，业务写入0；维护58样本含1次ConnectionError后恢复，不签连续性。已发布，不重放；继续真人清理/Jobs/文件HDD整链、故障/留存及59项。[标准覆盖与实际边界](qa/CONTAINER_FILE_RECYCLING_PURGE_RELEASE.md)。

2026-11-06清理a0634ad5标准四镜像/两宿主预构建与707校验通过，生产原版/原业务保持；准确CI42179735729因4个旧bootstrap链接文案断言失败（第1分片128成功），未覆盖。4b503ba6修正并扩两purge类型，类型/lint/构建及8预览通过；新增13项独立SQL/native/16字段Job与清理后HDD再次读取证明候选，关联91 root零跳过、8范围/14 CI合同通过。727文件封存，真实身份/清理未执行；继续新准确CI/同版本构建覆盖、真人文件HDD/Jobs整链与59项。[预构建、原失败和边界](qa/CONTAINER_FILE_RECYCLING_PURGE_PREBUILD.md)。

2026-11-06清理Jobs摘要候选fd8b9bc2及标题705bbed7已验证：固定16字段白名单、规划历史不改写、预留/Apply入口与删除回执分离、Unknown/人工处置及晚到证明接入；5650 Unit/782 Integration（7默认原生跳过）、1416前端单元、12摘要构建预览及修正后50单元/4预览、8范围/14 CI合同通过。真实隔离PG投影/历史/事务回滚宏1执行1通过且清理，外部投递0；28文件/14源码封存。生产与原业务三次保持、清理业务表仍无，未部署或签真人Jobs/文件HDD清理整链；准确CI、发布、故障/留存及59项继续。[候选、原失败与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_JOB_RESULTS.md)。

2026-11-06留存原件清理管理员API/Vue候选e56cb48b已验证：严格来源ID/幂等输入、来源目录及单独不可逆确认、原任务查询/取消与Unknown处置接入；5623 Unit/782 Integration（7原生默认跳过）、1391前端单元、8新+18既有构建预览、8范围/14 CI合同通过。真实隔离PG目录/游标/活动与已消费来源排除、取消释放及持久化回归1执行1通过并清理，外部投递0；59文件/24源码封存，类型/缺浏览器/错误选择器失败保留。生产及原业务三次保持、清理业务表仍无，未部署或签真人清理整链；Jobs、准确CI/发布、留存与其余59项继续。[候选与证据边界](qa/CONTAINER_FILE_RECYCLING_PURGE_API_UI.md)。

2026-11-06清理持久化/共享保护候选b2c4b9c0及a6e45e8c已通过真实隔离PG：EF迁移20261106060735、21 CHECK/15双向写入口、来源行锁内MAC、Reserved与Apply入口分离、租约/Job-Outbox-审计原子性与Worker接线通过；两轮实际宏各1执行1通过，新增完整peer和Finish审计回滚。5616 Unit/742 Integration（7默认原生跳过）/8范围/14 CI合同通过，62文件/45源码封存。生产/原业务完全保持，清理业务表仍无、未部署；管理员API/Vue、真人整链及59项继续。[真实PG与边界](qa/CONTAINER_FILE_RECYCLING_PURGE_PERSISTENCE.md)。

2026-11-06清理内部业务编排候选2f89445f已验证：独立来源MAC/确认、新意图/执行ID、Root预留入口/Reserved证明/不可逆Apply入口分离，重领只观察/取消原ID；62新检查含长调用撤权，5616 Unit/741 Integration（7原生默认跳过）/8范围/14 CI合同通过。385文件/377源码封存，测试编译/ACK时间/过期助手失败另记；真实生产/原业务保持，purge业务表仍无，未注册仓储或Worker/未部署。继续真实PG持久化/共享保护、页面整链及59项。[候选与真实边界](qa/CONTAINER_FILE_RECYCLING_PURGE_BUSINESS.md)。

2026-11-06清理1.58标准安装及签名RPC/HDD分项通过：产品857e018d准确CI12项成功，两个宿主build/runtime/新模块/空Root核验通过，四容器与运行checkout仍093f44a9。门禁a4f71264全新来源及两个新ID完成18/26拒绝、取消/迟到不清理、实际清理/重复不删、20帧/11新3原回执及live/final独立核验与第三次保持；3新范围+19证明/234相关root通过。724+209文件封存，2346保护/11核心/36回收22恢复及活动0保持，Root75-HDD83/恢复59/目录98/purge4。维护5采样含1次ConnectionError后恢复200，不签连续性；永久业务页面、故障/策略/归档恢复与59项继续。[实机及维护发现](qa/CONTAINER_FILE_RECYCLING_PURGE_AGENT.md)。

2026-11-06清理原生探针/独立证明候选95528cd3及18f9a40c已验证推送：固定父程序逐步放行、18计划/26操作拒绝、19新专项与记录/来源/围栏/HDD/物理FD证明、20帧严格语法已接。标准冻结源码自包含发布通过；真实1.57在key/操作前拒绝，门禁54+231+8共293检查零跳过，259文件/239源码封存。2346保护/11核心/093f44a9、36回收22恢复/活动0及Root72-HDD81/恢复59/目录98保持，purges namespace未安装。未签新1.58正向RPC/HDD/UI；继续标准安装、正向独立门禁及59项。[原生探针与准确边界](qa/CONTAINER_FILE_RECYCLING_PURGE_PROBE.md)。

2026-11-06清理协议/SDK/受限传输候选77b16c0d及探针修正913cfbf9已验证：独立五Unary/完整内容HMAC、Originals全计划、三态回执、Ready前禁写与固定Invocation停止/安装声明已接。5554 Unit、741 Integration（7原生默认跳过）、212回收root零跳过/12宿主/14 CI合同/8范围通过；真实1.57只读2能力帧后拒绝新清理，操作0/未读key，三组件修订一致。1186文件封存，CRLF及旧探针失败另留；2346保护/11核心/093f44a9、36回收22恢复/活动0、Root72-HDD81/恢复59/目录98保持，未安装/实际清理RPC/永久业务页面。继续原生探针、安装态整链与59项。[候选、失败及真实边界](qa/CONTAINER_FILE_RECYCLING_PURGE_RPC.md)。

2026-11-06留存原件实际清理内核候选73563cf0已验证：16专项/109关联/206回收相关Linux root零跳过，含12强杀切点；14前端CI合同/8范围通过。全新真实容器/HDD中明确Reserved后仅清理本轮原件，HDD数据inode/字节/属性保持，历史/来源Purged及本清理Completed、重复不删除/旧恢复拒绝与准确QA清理通过；136文件封存。2346保护/11核心/093f44a9、36回收22恢复/活动0、生产Root72/恢复59/目录98保持，HDD79→81只增本轮两文件。未安装/RPC/永久业务页面/自动策略，归档恢复与59项继续。[实机、不可逆边界与剩余门禁](qa/CONTAINER_FILE_RECYCLING_PURGE_KERNEL.md)。

2026-11-06长期清理来源围栏候选6f2023a6已验证：19专项/93关联/190回收相关Linux root零跳过、14前端CI合同和8范围通过；全新真实容器/HDD中Reserved阻止新旧/迟到恢复，明确取消Aborted/Released后新独立恢复Completed，原件/HDD保持及准确QA清理通过。140文件封存，原失败断言保留事实；2346保护/11核心/093f44a9、36回收22恢复/活动0、生产Root72/恢复59/目录98保持，HDD77→79只增本轮两文件。只签内部预留围栏，未安装/签名RPC/永久业务页面/实际purge/留存策略；继续真正清理及59项。[实机、恢复与版本边界](qa/CONTAINER_FILE_RECYCLING_PURGE_FENCES.md)。

2026-11-06长期清理只读预检候选13b6b3d0已验证：15专项/74关联Linux root零跳过、14前端CI合同通过；全新真实容器及当前配置HDD中生成/重核计划，两份负载和journal保持，匹配私有恢复claim阻止预检。原生QA恢复及自有fixture精确清理通过，35文件封存；2346保护/11核心/093f44a9、36回收22恢复/活动0、生产Root72/恢复59/目录98保持，HDD75→77只增本轮两历史文件。仅只读候选，未安装/RPC/永久清理业务/页面/实际purge/留存策略，计划不是删除授权；来源围栏、真实清理和59项继续。[实机候选与缺口](qa/CONTAINER_FILE_RECYCLING_PURGE_PREFLIGHT.md)。

2026-11-06独立恢复Unknown下共享宿主bind的跨容器目录延期/释放已实机通过：6098176f全新主/别名不同CID真实绑定同一目录，Unknown保护期间同目录意图自然延期版本2/4/6/8，产物/终态Root回执缺席、原Unknown完整SQL/Root/HDD/原件保持；不同管理员暂缓后唯一ACK，原目录ID在ACK后3.448秒开始并Succeeded，实际inode/1000:1000/0750与真实页面/匿名401通过。5专项/77关联root零跳过、清理前后独立通过，217文件/147源码闭包封存；别名只删容器，主fixture最终清理共享目录。2346保护/11核心/093f44a9保持，36回收22恢复/活动0，Root72-HDD75/恢复59/目录98。只签此组合，其他适用故障/跨写入、长期清理与59项继续。[实机与共享范围](qa/CONTAINER_FILE_RECYCLING_RESTORE_CROSS_DIRECTORY.md)。

2026-11-06独立恢复真正Unknown/跨管理员处置已实机通过：7bee0baa在原件已返回而本恢复仍Applying的精确三FD/当前HDD切点，仅NOREPLACE隔离本轮claim；原helper受控继续后从移动前起计2.444秒结束，产品重建围栏并保存Unknown/null归属。不同真实管理员暂不处置保持保护和原事实，再唯一ACK→Acknowledged/Job Failed/保护释放，Root仍Unknown/归属仍null，原件/来源Root/claim/HDD保持；两正常双端退出/普通9匿名5拒绝/取消retry0及清理前后独立通过。65相关root零跳过，193文件/137源码闭包封存；准备期断言/投影/语法失败另记。2346保护/11核心/093f44a9保持，35回收21恢复/活动0，Root70-HDD73/恢复56。只签此Unknown，跨写入/长期清理和59项继续。[实机及失败边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_UNKNOWN.md)。

2026-11-06独立恢复返回后同CID实例变化已实机通过：b1a9faa4精确returned-cut/当前HDD/三FD与13表其他工作0门禁，仅重启自有CID一次，PID3180251→3184123/StartedAt变化、配置/原件完整快照保持；原pidfd从重启前起计1.968秒结束（含受控SIGCONT），再正常双端退出/同subject重登三旧引用404，同执行Superseded/Completed/历史归属true而绑定false。真实Job17字段/普通9匿名5拒绝及清理前后独立通过，9专项/64相关root零跳过；178文件/126源码闭包封存，2346保护/11核心/093f44a9保持，34回收20恢复/活动0，Root68-HDD71/恢复53。只签本组合，真正Unknown/跨写入/长期清理与59项继续。[实机、时序和边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_INSTANCE_CHANGE.md)。

2026-11-06独立恢复Superseded新组合实机通过：3daded65全新来源原inode返回后，精确三FD/当前HDD和原helper停止态重核，仅NOREPLACE移动本轮原件；真实正常退出POST时原helper仍活，原pidfd5.807秒退出，同执行Superseded/Completed/历史归属true而绑定false，取消/ACK/retry0。两次双端退出/同subject重登三旧引用404、真实Job17字段/普通9匿名5拒绝及清理前后独立通过；9专项/47相关root零跳过。169文件封存，2346保护/11核心/093f44a9保持，33回收19恢复/活动0，Root66-HDD69/恢复50。只签目标移走+退出，实例变化/真正Unknown/跨写入/长期清理及59项继续。[实机与准确边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_SUPERSEDED.md)。

2026-11-06链接修复093f44a9准确CI12项与标准发布通过，真实身份Jobs四类型/桌面明色和320暗色8场景签收，正常双端退出/匿名401、管理写入与retry0；74文件封存。写后移组/停用工具05d3ae4a分别全新资源实机通过，原pidfd5.390/5.478秒、同执行Succeeded/Completed/成功claim与取消0、各普通9匿名5拒绝及清理前后独立通过；68关联root检查全过。原启动拒绝、ctime清理总失败及独立收尾均保留不补签，最终2346保护/11核心/093f44a9宿主保持、32回收18恢复/活动0，Root64-HDD67/恢复47。继续Superseded/Unknown、跨写入、长期清理和59项。[链接发布](qa/CONTAINER_FILE_RECYCLING_RESTORE_FOOTER_REAL_UI.md)与[撤权实机和失败边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_REVOCATION.md)。

2026-11-06链接注册修复093f44a9四镜像/两宿主预构建及707校验通过，生产150adfd/2346保护/11核心/29回收15恢复和Root-HDD保持；准确CI仍待浏览器全终态。补3项真实临时inode写后检查，21相关root全过零跳过：已证明返回但当前绑定失效为Completed/Superseded，不能硬签Unknown；非安装RPC/SQL/UI实机验收。继续准确CI/标准覆盖/真实页，再撤权和按事实分流的故障矩阵/长期清理及59项。[预构建与结果边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_RETURNED_OUTCOMES.md)。

2026-11-06页尾150adfd准确CI12项全绿、标准发布与六组件/迁移核验通过；64维护样本全200不签瞬时连续，2346保护/11核心限定保持及29回收15恢复完整行不变。真实Jobs首项发现生产漏注册ElLink，未签页面；修复注册并增加真实bootstrap链接回归，旧产物失败保留，候选8预览/25单元/类型lint构建通过。继续新准确CI/覆盖/全新真实页复验，再写后撤权、Unknown、长期清理及59项。[发布、真实失败与候选](qa/CONTAINER_FILE_RECYCLING_RESTORE_FOOTER_BOOTSTRAP.md)。

2026-11-06独立恢复写后实时撤权候选已补齐：精确returned-cut/当前HDD后仅变更本轮临时所有者，原pidfd退出、同执行Succeeded/Completed/成功claim及取消0须独立核验。7新增/63相关root测试全通过零跳过，静态复核通过；生产2346保护/11核心/29回收15恢复及Root-HDD保持，新实机撤权未运行。继续页尾准确CI/标准发布和真实页复验，再两轮写后撤权及59项。[候选与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_REVOCATION_CANDIDATE.md)。

2026-11-06任务页尾修复发布目标150adfd四镜像/两宿主预构建与707校验通过，2346保护/11核心/29回收15恢复完整行及Root-HDD保持，25定向通过。准确CI42131426329仍有6浏览器分片运行；私有标准发布/生产核验/只读真实Jobs门禁已准备但未执行，生产仍3d80。继续准确CI、标准覆盖与真实页尾复验，再写后撤权/Unknown、长期清理及59项。[预构建与恢复入口](qa/CONTAINER_FILE_RECYCLING_RESTORE_FOOTER_PREBUILD.md)。

2026-11-06独立恢复写后正常退出已实机通过：01f05323全新来源准确本Root Applying/原来源Restored/原inode返回、三FD/当前HDD切点；真实BFF退出POST被观察时原helper仍活，原pidfd5.848秒退出，同执行Succeeded/Completed与成功claim保留，取消0。两次双端退出/重登三旧引用404及历史200、原Job/权限和清理前后独立passed；132工具/8范围，2346保护/11核心及3d80保持，Root58-HDD61/恢复Root38。另修Job串用ACL提示候选f51f4735，25定向/类型lint构建通过但未部署；继续CI/复验、写后撤权/Unknown与59项。[实机和候选边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_LOGOUT.md)。

2026-11-06独立恢复写后Agent重启已实机通过：bbf5a2ce全新来源准确本Root Applying/原来源Restored/原inode返回、三FD和当前HDD切点，固定Agent重启后原helper0.010秒退出；Agent新PID/维护PID及全部容器保持，同执行Succeeded/Completed/本操作归属true，成功claim保留、取消0。152维护样本全200/healthy/Ready/no-store不签瞬时连续；原Job/权限/双端退出和清理前后独立passed，128工具/8范围，2346保护/11核心限定保持，Root56-HDD59/恢复Root35。继续写后退出/撤权、Unknown等矩阵与59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_AGENT.md)。

2026-11-06独立恢复写后Worker强杀已实机通过：3e9f44e9全新来源准确本Root Applying/原来源Restored/原inode已返回、三FD与当前HDD切点，固定Worker SIGKILL后原helper0.111秒退出；同容器镜像恢复，原lease自然87.465秒/41样本后同执行Succeeded/Completed、本操作归属true/成功claim保留，取消0不冒称写前Failed。原Job/权限/双端退出与清理前后独立通过，报告键仅改名后三次只读复核；124工具/8范围，2346保护/11核心限定保持，Root54-HDD57/恢复Root32。继续其他写后/Unknown矩阵与59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_WORKER.md)。

2026-11-06独立恢复写后页面取消已全新资源实机通过：52b7e0cb准确本Root Applying/原来源Restored/原inode已返回切点，固定进程三FD与当前HDD复核后唯一取消POST202，原pidfd5.861秒退出；同执行Succeeded/Completed、本操作已恢复、成功claim保留，不冒称Canceled。原Job/权限/两次双端退出及清理前后独立通过；120工具/8范围。首轮旧文案等待失败与只读收尾错误保留，不重放/补签；2346保护/11核心及3d80保持，Root52-HDD55/恢复Root29。继续其余写后/Unknown等矩阵和59项。[实机与失败边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_POSTRETURN_CANCEL.md)。

2026-11-06独立恢复写后切点候选f2d556bd已验证：仅本Root Applying/原来源已Restored/精确claim与原inode回归且trash缺席可计切点，沿用固定进程/三FD/pidfd与停后重验；11新/116关联root零跳过，真实临时rename+SourceReturned自有子进程SIGKILL与局部恢复Completed/不重做rename通过。HDD/存活有明确替身，未做安装RPC或真实页面写后；只读拒绝8终态、2346保护/11核心和旧业务Root-HDD保持，生产信号/RPC/身份变更0。接全新资源实机写后与Unknown等矩阵/长期清理及59项。[候选与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_RETURNED_CUT.md)。

2026-11-06独立恢复Worker强杀/Agent重启已分别实机通过：88b1d2bf全新来源准确Applying/三FD/当前HDD切点，原helper0.114/0.013秒退出；Worker同容器镜像恢复，原租约自然84.681秒/40样本后同执行Failed/Aborted、不改SQL时钟，来源Trashed/未恢复。Agent新PID且维护PID保持，153实际维护样本全200不签瞬时连续。原Job/权限/双端退出及清理前后独立通过；105工具/8范围，2346保护/11核心保持，Root48-HDD51/恢复Root23。继续Unknown等矩阵/长期清理与59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_RESTARTS.md)。

2026-11-06独立恢复实时移组/停用两场景已实机通过：146ce5f7两轮全新资源准确Applying/三FD/当前HDD切点，只改对应临时所有者且确认前后原helper仍活，原pidfd2.951/2.877秒退出；取消/原退出POST0，Canceled/Aborted、来源Trashed/未恢复，claim清除、Outbox0。403失权页/登录页、提示清除、另一管理员只读原Job、普通9匿名5拒绝与清理前后独立通过；87工具/8范围，初稿语法失败保留，2346保护/11核心与3d80保持，Root44-HDD47/恢复Root19。继续重启/Unknown等矩阵和59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_REVOCATION.md)。

2026-11-06独立恢复执行中正常退出已实机通过：5ac8641c全新资源准确Applying三FD/原件/HDD切点，原helper存活时观察真实BFF退出POST，原pidfd约3.170秒退出（放行前起计）；取消POST/审计0且取消时间空，Canceled/Aborted、来源Trashed/本操作未恢复。两次Cookie/OIDC退出、重登三旧引用404/历史读取200、原Job/权限与清理前后独立通过；65工具/8范围，2346保护/11核心及3d80保持，Root40-HDD43/恢复Root15。继续撤权、重启等矩阵与59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_INFLIGHT_LOGOUT.md)。

2026-11-06独立恢复执行中写前取消已实机通过：91b5b16d全新资源真实Auth/Vue确认后，原helper经三内核FD/Invocation/claim及当前SQL/原件/HDD匹配暂停；页面唯一取消，原pidfd约3.272秒退出（计时始于放行前），Canceled/Aborted、来源仍Trashed/本操作未恢复、claim清除、Outbox0。原Job/普通9匿名5拒绝/两次双端退出及清理前后独立通过；55工具/8范围，2346保护/11核心及3d80保持，Root38-HDD41/恢复Root13。仅此切点，继续其余故障/长期清理和59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_INFLIGHT_CANCEL.md)。

2026-11-06独立恢复写前切点候选033f80eb已验证：新恢复/原来源/claim与原留存完整绑定，固定restore进程的MainPID/Invocation/cgroup及三个内核FD匹配后才可pidfd暂停，停止后重验；12新/51关联root检查零跳过。两项夹具路径初稿失败保留，真实只读拒绝两Completed及实际Agent，2346保护/11核心/业务Root-HDD保持，生产信号和新RPC均0。真实页面执行中取消仍待；继续故障矩阵/长期清理和59项。[候选及准确边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_CUT_CANDIDATE.md)。

2026-11-06独立回收恢复常规真实整链已通过：32146117全新资源/临时真实Authentik身份，Vue来源回收→Ready取消→另建恢复成功、17字段Jobs/原inode/HDD、普通9/匿名5拒绝、两次双端退出与5旧引用隔离，清理前后独立通过。首轮jsonb/退出诊断失败及新意图API收尾保留；2346保护/11核心与3d80部署保持，Root36-HDD39/恢复Root11。执行中故障、长期清理及59项继续，不升整项完成率。[真实页面与失败边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_REAL_UI.md)。

2026-11-06独立回收恢复已标准覆盖：准确3d80d17的CI12项全成功，六组件/HTTP及生产迁移1/CHECK19/fence14/guard1通过；新意图/活动0，旧16回收行、2346保护内容和八数据库原身份按边界保持。55维护采样全200不签瞬时连续，三真实资源一致/匿名401；尚无本批真实身份恢复任务，继续Vue/Jobs/原inode/HDD整链、故障及长期清理和59项。[发布与准确边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_RELEASE.md)。

**2026-10-21当前路线：59项单工作站实用版。** 用户取消多节点/企业租户并授权精简，共17项移出，见[范围决策](SCOPE_SINGLE_WORKSTATION.md)及[当前清单](GOAL_P0_P5.md)。P0/P1稳定与管理缺口→P2文件/恢复/本机网络→P3实用网站与多语言开发空间→P4通知/GitLab/身份门户与安全→P5单机安装/验收/master交付。开发空间不等待邮件/DNS/租户/第二主机；原编号不重排，以下76项和M0–M3/HOLD保留为历史。

2026-10-13 起实施顺序与完成标准已由 [P0–P5 全量基线](GOAL_P0_P5.md) 替代。以下 M0–M3/P1/HOLD 表保留为历史，不得继续用 HOLD 排除新目标；新版目标已激活，直接实施，不先做原型。

10月13日新增P3-13–P3-18开发空间，使当时清单达到76项；10月21日精简后这六项完整保留。按空间/环境→代码导入→IDE/调试→任务→报告→生命周期/隔离推进，依赖P0权限任务指标、P1容器及P2文件备份；不等待P4 GitLab，不再有P5租户/多节点前置条件。空间资源上限和所有者授权仍必须实现，详见[开发空间分阶段任务](DEVELOPMENT_WORKSPACES.md#9-任务依赖与验收)。

本文把 [FEATURES.md](FEATURES.md) 拆为可执行任务。顺序按依赖和风险排列，不代表工期承诺。所有任务在 `dev` 或功能分支完成，`master` 只接收可部署版本。

## 当前P1/P2文件推进点（2026-11-06）

2026-11-06独立恢复Jobs摘要候选：f08d53e3固定17字段、原回收/本恢复ID派生校验、Unknown/null归属及迟到证明处置、任务服务和Vue白名单已接；5463 Unit/741 Integration（7默认原生跳过）、1369前端单元/4构建预览组合/真实隔离PG投影与8范围通过。原失败保留，生产保持未部署；继续准确CI、标准发布和真实身份文件HDD任务页整链。[摘要与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_JOB_RESULTS.md)。

2026-11-06独立恢复API/Vue候选：f6cb18db接严格sourceIntentId输入、分页MAC校验来源目录、新确认/查询/取消及独立Unknown处置；5437 Unit/741 Integration（7默认原生跳过）、1351前端单元、35HTTP/7来源新检查、10构建预览交互和真实隔离PG目录查询通过。布局/环境/夹具失败保留，生产未迁移部署/Root与身份保持；Jobs投影、真实整链及59项继续。[候选、预览和真实边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_API_UI.md)。

2026-11-06独立恢复持久化候选：a222316f/最终工具0714a7b7，EF迁移20261105184338、来源行锁内MAC复核、19CHECK/14双向围栏、租约/双Job-Outbox-审计原子性与Worker接线通过真实隔离PG。5430 Unit/706 Integration（7默认原生跳过）/8范围通过，三次夹具失败及清理保留；生产表仍无、Root与两宿主/四容器保持，API/Vue与真人整链待完成。[真实PG及边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_PERSISTENCE.md)。

2026-11-06独立恢复内部编排候选：0a714ec8新增永久意图模型/仓储契约、已授权原回收意图来源解析与完整source MAC、新确认/执行ID及Inspect优先/Unknown保护；54新/5428 Unit、705 Integration（7默认原生跳过）与8范围通过。两次实读生产保持，恢复业务表/EF映射及运行时Workflow仍无；继续真实PG/共享保护/Worker/API/Vue和真人整链，59项及原完成率不变。[候选与准确边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_BUSINESS.md)。

2026-11-06首轮自有失败来源已离线原inode归位并精确清理：b3d00e1c，原容器已自然退出，仅QA收尾、无产品恢复RPC或实例重绑定；旧Trashed Root/HDD及失败证据逐字节保留。两次独立检查/第三次实读、121工具/8范围通过，2346保护/11核心/Root32-HDD35/恢复Root5/目录96保持。接独立永久业务/真实PG/Worker/API/Vue及真人整链，59项及原完成率不变。[人工收尾与产品边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_OWNED_RECOVERY.md)。

2026-11-06独立恢复安装态分项：产品f333准确CI12项成功，标准宿主安装/运行时及新Root校验通过；修订探针46d10784全新资源32拒绝、11新/3原回执、原inode/HDD与清理前后独立核验通过。首轮指纹预期失败和原来源留存保留待恢复清理；永久业务/UI/故障矩阵继续。2346保护/11核心/目录96保持，回收Root32-HDD35、新恢复Root5；四容器仍58/两宿主f333，59项及原完成率不变。[实机分项与失败边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_AGENT.md)。

2026-11-06独立恢复探针补充：9eb6e6c9原生探针/原件与物理核验工具候选通过16新专项、109工具/54原生组/8范围及标准自包含构建；真实1.56观测两能力后签名前拒绝。生产58、Root28/HDD31/目录96及2346保护保持，1.57未安装/新恢复RPC未签，永久业务和页面继续。59项、25%–35%粗估、整项0/59、阶段0/6、AI子计划0%保持。[检查与准确边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_PROBE.md)。

2026-11-06 独立恢复1.57协议/SDK/受限传输候选a3dabd9e已验证：四Unary/独立域完整HMAC、新ID及原来源/留存身份/HDD摘要绑定，递归未知字段与optional三态、Python兼容完整计划指纹/精确数值/UTF8保持，Ready绑定后才发body/固定Invocation停止与安装声明已接。77新/5369单元、705集成（7原生默认跳过）、585原生/54组、93工具/8范围通过；构建命名及夹具初稿错误已修正并封存。真实旧Agent1.56仅2能力帧后明确拒绝、操作0/未读key，三组件探针来源匹配；222证据/198源码。生产58、2346保护/11核心/Root28-HDD31/目录96保持，新namespace未安装；新RPC安装态、永久业务/页面仍待，继续其链及59项。[协议、修正与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_RPC.md)。

2026-11-06 独立恢复内核候选da00d990已实现并验证：新ID/journal、原来源/留存inode/HDD摘要预检、持久来源claim、独立Discard及不续做恢复；六个真实自有子进程SIGKILL切点、原子不覆盖和丢记录不冒认成功通过。configured claims目录缺失及矛盾记录边界已收紧，旧传输固定claim路径/错误映射与安装声明已接。23新/48原生组/579原生回归/93工具/215 C#/8范围通过，176证据含162源码；2346保护/11核心/Root28-HDD31/目录96及生产58保持，新namespace未安装。仅原实例临时I/O/显式存活与HDD证明替身，未签专用协议、永久业务或UI实机；继续该链及59项，不升完成率。[候选、发现与边界](qa/CONTAINER_FILE_RECYCLING_RESTORE_KERNEL.md)。

2026-11-05 回收Unknown跨容器目录延期/释放已实机通过：2507c6a5，全新两容器、另一管理员真实计划/登记，四次自然延期版本2/4/6/8且目录/Root回执缺席、原Unknown/保护/Outbox1/Root-HDD/移位原件保持；暂不处置不释放，唯一ACK后4.914秒同一目录ID开始并Succeeded，实际inode/1000:1000/0750及原页面可见。93工具/8范围，155证据/102源码，清理前后两业务独立核验和精确清理通过；目录Root94→96仅本ID两项，回收Root26→28/HDD29→31、2346保护/11核心及旧失败partial保持。仅签该writer配对，继续独立恢复/长期清理及59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_CROSS_DIRECTORY.md)。

2026-11-05 回收同CID实例变化+正常退出Unknown组合已新资源实机通过：05fc50c4，PID1417914→1419903、CID/镜像/挂载/安全预算保持，宿主及新命名空间原文件九字段/字节属性保持；原helper7.723秒退出（含重启与随后退出）。Unknown/Running/保护和Outbox1保持，另一管理员暂不处置后全快照不变，再唯一ACK至Acknowledged/Job Failed/Outbox0；原绑定、null源事实及Root-HDD保持，ACK后新实例仍活。86工具/8范围、143证据/102源码、页面/审计/权限拒绝/两次退出及清理前后独立通过，Root24→26/HDD27→29、2346保护/11核心保持。仅签该组合，继续跨写入、独立恢复及59项。[实机与边界](qa/CONTAINER_FILE_RECYCLING_INSTANCE_CHANGE.md)。

2026-11-05 回收源路径移位消失+正常退出Unknown已在全新资源实机通过：门禁dd2cd970，原helper1.802秒退出；Unknown/Running保留保护与1条Outbox，源事实null、原inode/字节另名保持。另一管理员“暂不处置”后SQL/Root-HDD/物理完全不变，再唯一ACK202至Acknowledged/Job Failed、保护释放/Outbox0，原事实/执行保持。实际页面/审计、普通8匿名4拒绝、两次双端退出及清理前后独立通过；78工具/8范围，139成功及131失败/API补救记录保留，各100源码，Root20→24/HDD23→27、2346保护/11核心保持。原零Outbox断言及Node超时已修正，旧门禁不补签；继续实例变化/跨写入、恢复和59项。[实机与失败边界](qa/CONTAINER_FILE_RECYCLING_UNKNOWN.md)。

2026-11-05 回收执行中Worker强杀/Agent重启两项已在HDD已验证、源未移除切点实机通过：门禁62e19fb5，原helper0.098/0.011秒退出；Worker原租约自然83.592秒/40采样，原绑定/保护/源保持，期限后原执行Failed/Aborted、不重做移除。原权限、页面/Job摘要、普通8匿名4拒绝、双端退出及清理前后独立通过；Agent约30.723秒重启/维护153样本200不签瞬时连续。68工具/8范围、130+128证据各98源码，Root16→20/HDD19→23、2346保护/11核心保持，旧失败partial保留。继续Unknown/跨写入、独立恢复和59项。[实机及边界](qa/CONTAINER_FILE_RECYCLING_RESTARTS.md)。

2026-11-05 回收执行中实时移组/停用两项已在HDD已验证、源未移除切点实机通过：门禁d413cb97，精确身份一次变更确认后原helper仍活，产品分别1.789/1.770秒停止；取消/原退出POST均0，SQL取消时间空。原会话403页/登录页及引用清除、不同管理员原Job摘要/零管理写、源/HDD与清理前后独立证明通过。59回收工具/12身份/8范围，各126证据含98源码；Root12→16/HDD15→19、2346保护/11核心及旧失败partial保持。继续重启/Unknown、独立恢复及59项，不升整项完成率。[实机与边界](qa/CONTAINER_FILE_RECYCLING_REVOCATION.md)。

2026-11-05 回收执行中正常退出已在HDD已验证/源未移除切点实机通过：门禁c149b67f，真实BFF退出POST时原pidfd仍活、1.972秒退出；取消POST0/SQL取消时间空，同账号重登旧意图404，两次双端退出与原Job摘要、源/HDD原件、清理前后独立证明通过。53工具/8范围，127证据含启动属主拒绝保留；Root10→12/HDD13→15、2346保护/11核心保持。仅签该切点，继续撤权/停用、重启、Unknown、独立恢复及59项，不升完成率。[实机与边界](qa/CONTAINER_FILE_RECYCLING_INFLIGHT_LOGOUT.md)。

2026-11-05 回收执行中HDD已验证/源未移除切点取消已在新资源实机通过：最终9e7500f4，精确MainPID/Invocation/cgroup/双FD和pidfd后STOP，实际Vue明确取消，原helper1.754秒退出；Canceled/Aborted、源inode字节属性与真实Canceled HDD原件保持，原Job摘要/普通8匿名4拒绝/双端退出、清理前后独立证明通过。47工具/8范围，127成功证据与107+111旧失败保留，未验证partial也保留；Root8→10/HDD11→13，2346保护/11核心保持。仅签该切点，继续退出/撤权/重启/Unknown、恢复和59项。[实机与失败边界](qa/CONTAINER_FILE_RECYCLING_INFLIGHT_CANCEL.md)。

2026-11-05 回收执行中切点QA候选645d859b已实现：完整原计划/源inode字节属性、当前systemd MainPID/Invocation/cgroup及双内核FD绑定后才允许pidfd STOP，未STOP不发CONT；12专项/44关联/8范围通过。正向Proc为替身、文件与自有子进程为实际临时I/O，未对生产helper发信号或签取消实机。2346保护/11核心/Root6-HDD9保持。继续新资源真实取消门禁及退出/撤权/重启/Unknown、恢复和59项，不升完成率。[观察器与边界](qa/CONTAINER_FILE_RECYCLING_CUT_CANDIDATE.md)。

2026-11-05 回收Ready正常退出/重登隔离/自然到期已在新资源实机通过：76475a18门禁，原会话401、新同Subject旧ID/key/确认404，两次正常双端退出；168观测约297秒自然Expired，SQL晚原期限0.134秒，无执行/取消，原规划Job历史保持。清理前后独立证明、普通8/匿名4拒绝、原件和Root6/HDD9、2346保护/11核心保持。117新证据/旧109失败封存均保留；初版弹窗遮挡退出超时原门禁仍失败。32工具/8范围通过并补CI覆盖，继续执行中矩阵/恢复和59项，不升完成率。[实际结果与失败边界](qa/CONTAINER_FILE_RECYCLING_READY_LOGOUT.md)。

2026-11-05 回收常规真实整链已在58b8174通过：新自有普通文件/真实Authentik与Vue完成写前取消、正常回收和原Job摘要；取消后停浏览器并实读原inode/字节属性保持，再唯一确认回收，SQL/Root/HDD和清理前后独立核验通过。普通8拒绝/匿名4拒绝、正常双端退出和身份/自有资源清理通过，历史保留。26工具/8范围，130证据封存；Root4→6/HDD7→9，2346保护/11核心/旧业务保持。仅签两形态，不签恢复业务/异盘或完整故障，继续矩阵及59项，不升整项完成率。[实机与准确边界](qa/CONTAINER_FILE_RECYCLING_REAL_UI.md)。

2026-11-05 回收版本58b8174已准确CI12路全成功并标准覆盖，实际六组件/HTTP及宿主映射一致；三应用替换、八数据库平台身份保持、11核心healthy。生产迁移1/CHECK18/fence13/guard1且意图0/活动0，2346保护内容仅账本变化和限定安装元数据；旧Root/HDD/业务保持。实际三个前端资源与容器一致、匿名两GET401、Agent能力minor56只读通过；维护78采样200不签瞬时连续。60证据封存，未签真实身份/文件回收业务整链。继续新资源真实页面验收、故障、独立恢复和59项，不升完成率。[发布与生产证明](qa/CONTAINER_FILE_RECYCLING_RELEASE.md)。

2026-11-05 回收发布前置58b8174已完成四镜像冻结预构建/实际image ID与build-info核验，运行目录已fast-forward；原203/EXEC启动失败保留，改用标准bash调用后构建成功。准确CI42017763151仍运行，6检查已成功（含浏览器1/6），其余5分片/最终聚合待终态。发布及后置脚本已准备但未执行，未迁移/替换服务或签真实页面；2346保护/11核心及旧业务Root/HDD保持，宿主3725aa7/应用34153d2。继续CI终态、标准覆盖与真实整链和59项，不升完成率。[预构建、CI与边界](qa/CONTAINER_FILE_RECYCLING_RELEASE.md)。

2026-11-05 回收Job安全摘要d51acfce已接事务内快照、OperationService白名单和Jobs展示；14字段不含命令/路径/账号/授权，保留Unknown空值，已恢复不算新回收成功，缺失/损坏不显示任意JSON。5292单元、705集成（7默认原生跳过）、1328前端及生产预览4组通过；真实隔离PG明确执行新摘要阶段并清理成功，身份/Root为夹具。2346保护/11核心/Root4-HDD7保持。继续准确CI、标准部署和真实身份/文件/Job/HDD整链、恢复及59项，不升完成率。[摘要、PG与边界](qa/CONTAINER_FILE_RECYCLING_JOB_RESULTS.md)。

2026-11-05 回收Vue候选ce73c4ee已接普通文件回收、原引用预检/确认/取消和当前管理员Unknown处置。1316前端单元（24新契约）、类型/lint/构建/格式通过；生产预览8项与旧所有者2项小屏回归通过，含明暗/长警告、丢响应后原key查询和处置不重发。夹具/断言及类型初稿失败保留；浏览器身份/API为夹具，未部署或签真实整链。继续任务摘要、CI部署与真实验收、独立恢复和59项，不升完成率。[页面、修正与边界](qa/CONTAINER_FILE_RECYCLING_VUE.md)。

2026-11-05 回收管理员API候选c570ac4d已验证：严格正文/幂等键、原登录查询/确认/取消、当前管理员Unknown处置与有界查询已接；705集成通过（7默认原生跳过，含45回收相关/44新HTTP）。跨管理员夹具授权403原失败保留，修正后全量通过；MVC/Cookie/CSRF为真实回环，身份/仓储/RPC为夹具。生产未部署，Vue/任务摘要与真实整链仍待。继续前端、CI部署、独立恢复及59项，不升完成率。[接口、失败与边界](qa/CONTAINER_FILE_RECYCLING_API.md)。

2026-11-05 回收持久化候选d177702已通过真实隔离PG：EF迁移/18CHECK、不可改写请求计划执行和回执、13双向fence、同容器路径与全局/主体预算、Job/Outbox/审计事务、租约及Unknown明确处置已接；Worker/DI和通用重试拒绝/Outbox隔离完成。5271单元、661集成通过（7默认原生跳过），独立1项原生复合测试明确执行回收阶段并清理成功；身份/Root回执及期限时钟为夹具，不签页面/HDD整链。56证据封存，2346保护/11核心/Root4-HDD7保持，生产新表/迁移不存在、宿主3725aa7/应用34153d2。继续管理员API/Vue/任务摘要、准确CI部署与真实整链、独立恢复和其余59项，不升整项完成率。[PG、保护及准确边界](qa/CONTAINER_FILE_RECYCLING_PERSISTENCE.md)。

以下为此前候选和实机分项：

2026-11-05 回收内部业务候选6607b73已验证：独立意图/请求计划执行确认回执MAC、原登录幂等/期限、可变属性快照、先观察再写、开始后不重做、当前权限/租约复核与Unknown原事实处置已实现；Restored不计新回收成功，恢复业务须独立意图。5269单元零失败零跳过（194回收相关，新增120），集成项目Release构建0警告错误；错误预检输出重试与处置查询期间撤权缺口已修正。内存仓储/模拟身份RPC不是PG或页面验收，未注册生产Worker/API/Vue，未覆盖或重放实机操作；旧2346保护/11核心/回收Root4-HDD7保持。继续真实PG、全部写入共享保护、Worker/API/Vue及恢复业务和59项，不升完成率。[候选、验证与未验边界](qa/CONTAINER_FILE_RECYCLING_BUSINESS.md)。

以下为此前安装态分项与历史接续：

2026-11-05 回收安装态分项已通过：准确3725aa7/12路CI后标准安装Agent与MaintenanceHost、Agent协议1.56，实际宿主exe/DLL映射及59helper核验；应用仍34153d2。全新自有普通文件签名RPC完成31拒绝、写前Discard及真实回收/独立job恢复和重放，共13回执；Root/HDD/原inode字节属性与清理前后独立核验通过。2346保护内容/11核心/旧历史业务保持，维护71采样全200不签瞬时连续性；differentSourceDevice=false不签异盘灾备。22专项/8范围通过，25+141证据封存，校验脚本0755例外等原失败保留。继续永久业务、PG共享保护、Worker/API/Vue与真实身份整链、剩余故障和59项，不升整项完成率。[安装、实机与准确边界](qa/CONTAINER_FILE_RECYCLING_AGENT.md)。

以下保留此前阶段记录，不覆盖上面的当前接续：

当前接续：b880208已准确12路CI/正常覆盖，新真实取消/引用重载及新上下文认证退出分项通过，保留原总脚本失败和旧因果未证边界。避免重做七类写入；下一批进行中取消/实时撤权/重启租约、Partial/Unknown/跨写入和路径磁盘矩阵，再递归ACL恢复/可恢复删除与其余59项。[覆盖、真实取消和认证补验及边界](qa/CONTAINER_RECURSIVE_ACL_AUTH_RELEASE.md)。

此前各条是当时阶段记录，不覆盖本条当前接续：

当前接续：七类真实递归ACL常规分项已留证，三批原总门禁仍失败；取消/重载引用、普通匿名和原正常退出尚未过。先取得b880208准确CI并标准覆盖，在新资源仅复验取消/认证与引用诊断，保留七类原件，避免重复成功写入；再完整故障/递归恢复/删除及其余59项。[真实分项、三次失败与修复候选](qa/CONTAINER_RECURSIVE_ACL_REAL_UI_PARTIAL.md)。

此前各条为当时阶段记录，以本条为当前接续：

当前接续：c020c24已取得12路CI并完成标准覆盖/生产迁移与六组件安装核验；真实页面常规8场景仍待。先做新的Authentik→Vue→文件/HDD整链、权限/原引用/正常退出与独立精确清理，再进行中故障/递归恢复/可恢复删除及其余59项。[标准发布、生产迁移与未验边界](qa/CONTAINER_RECURSIVE_ACL_RELEASE.md)。

以下为此前候选和分项的当时记录，不覆盖本节当前接续：

当前接续：递归ACL API/Vue候选c020c24已提交推送，严格传输/完整目标和异常处置、原引用与小屏、通用重试保护均已接入。4651后端单元/569集成（7默认原生跳过）、1161前端单元及构建检查通过；170生产预览配置浏览器（30新+140关联）通过。下一批准确CI后正常覆盖和真实身份/文件/HDD整链，再进行中故障/递归恢复/可恢复删除与长期清理。[候选、失败与未验边界](qa/CONTAINER_RECURSIVE_ACL_API_UI.md)。

以下保留此前分项的当时状态，旧“下一步”不覆盖本节当前接续：

224f57c已接真实仓储/迁移、全部写入对称屏障/路径预算及DI/Worker代码，并通过[真实隔离PG分项](qa/CONTAINER_RECURSIVE_ACL_PERSISTENCE.md)。生产表/新Worker循环仍未上线，接下来管理员API/Vue后标准覆盖与真人文件/HDD整链，不能把合成回执数据库测试算作页面验收。

内部编排0168d5b/4b01148候选与ReceiptHash/列表边界已实现验证，149新增专项/4649单元与490集成通过，7默认原生跳过；[候选与未验门槛](qa/CONTAINER_RECURSIVE_ACL_BUSINESS.md)。下一批先接真实PG仓储/迁移与全部写入屏障，再Worker/API/Vue；内存仓储测试不算共享路径或持久化验收。

递归ACL已完成[安装态签名RPC/HDD及单项ACL兼容分项](qa/CONTAINER_RECURSIVE_ACL_AGENT.md)，下一步永久意图/Job/outbox与共享路径保护、Worker/API/Vue，再真实Authentik页面整链及完整故障矩阵。递归ACL历史恢复、可恢复删除/长期清理仍未完成；59项主任务不因底层分项升完成。宿主运行7cb3935/1.53，四容器及发布账本仍28062da，维护零中断仍未签收。

## 当前前端UI改造计划（2026-10-30，归属P0-08）

用户指定的明暗指标卡/变更摘要风格已纳入实施，详见[前端视觉规范与参考图](UI_STYLE_GUIDE.md)。当前状态为**待实施、待真实页面验收**，主清单仍为59项，不增加独立原型审批阶段。

1. **DEV-UI-001：统一卡片语言。** 以现有Element Plus/Whale Deck主题变量统一工作面、轻边框、圆角、间距、文字层级和轻量操作；保留顶栏/侧栏与减少动画。
2. **DEV-UI-002：迁移指标卡。** 概览、主机和容器指标采用当前值+小趋势图+适用次指标，使用真实数据，保持单位/时间窗和缺口/过期/离线事实。
3. **DEV-UI-003：迁移任务与变更摘要。** 顶部汇总、紧凑行、少量预览+展开，覆盖当前所有者等P1/P2文件流程；原值/目标值、权限、确认、取消与Unknown恢复保持可用。
4. **DEV-UI-004：逐页回归与实机验收。** 按320–1920px、明暗/系统主题、键盘和触摸验证布局与真实动作，完成相关前端检查及部署后的真实身份/数据/截图证据。

该计划与现有业务开发衔接：新增页面按新规范实现，已有页面逐批迁移。所有者永久任务/API/UI、递归、ACL和删除等功能继续保留；文档登记不计作UI完成。

## 当前新增：完整C#酒馆与AI看板娘（2026-10-30，待实施）

用户明确追加，归P4-08、P0-08/P5-05及关联身份/恢复/交付工作；59个主ID保持，新增范围以[272个ST+6个PET账本](AI_TAVERN_ACCEPTANCE.md)逐条追踪，不能用总数不变掩盖工作量。完整[设计/事实/权限/依赖与验收](AI_TAVERN_MASCOT.md)优先于早期酒馆Node+Subscriptions桥接研究。所有者永久业务/递归/ACL/删除等当前任务保留，不将本次登记算新完成项。

| 子任务 | 本批可交付内容 | 依赖 / 收口 |
| --- | --- | --- |
| DEV-AI-001 | 272条固定行为/依赖审计、参考Cindy的统一供应商/用途/Secret契约、Live2D动作目录/事件与C#权限/EF模型 | 现有BFF/PG/Valkey；逐项来源及差分输入，不交空表/空接口 |
| DEV-AI-002 | C#集中供应商配置/发现/显式测试/能力/用途绑定，酒馆统一生成/续流与角色/完整聊天及Vue入口 | 001；真实模型、导入导出、跨用户拒绝和在途故障恢复 |
| DEV-AI-003 | 世界书/提示管理/模板/分词/采样/调试、宏/正则/STscript/快捷回复 | 002；固定上游行为差分、恶意输入/资源上限和真实配置请求 |
| DEV-AI-004 | RAG/总结/翻译/图片/语音/立绘/Live2D/VRM及14随包模块 | 002/003与实际依赖；媒体/索引/实际输出/失败和Vue证据 |
| DEV-AI-005 | 66目录扩展逐项源码/许可/依赖审计及功能迁移/隔离兼容、完整生命周期 | 001/003/004按能力依赖；每个扩展独立验收，不承诺原JS/Node直接加载 |
| DEV-AI-006 | Vue Live2D对话页、统一酒馆AI、结构化动作/表情、角色包/物理/碎碎念/同一会话/睡眠 | 002/003及004中所需Live2D/TTS/授权模型资源；PET动画/物理/碎碎念/对话/睡眠（余额归007）及8个PET-L2D子门槛、明暗移动/减少动画/退出/多标签 |
| DEV-AI-007 | C#真实余额/额度查询、隐私/采样/预算/刷新及状态动画 | 002/006与真实账户；PET-BALANCE，未知/不支持不伪零，额度不冒充现金 |
| DEV-AI-008 | 安装升级、依赖/素材锁定、HDD完整恢复、新机/离线、负载/安全/真实UI和最终交付 | 所有ST/PET及16个PROVIDER/L2D子门槛逐条证据，未提供外部依赖不算通过；master仍须整体验收 |

后续明确：[供应商与Live2D细化](AI_PROVIDERS_LIVE2D.md)将模型连接集中到Whale Deck配置层，所有看板娘AI经酒馆使用该能力；对话页Live2D及AI动作是必需项，视频回退不算正常验收。按批直接实现前后端，不增加原型审批阶段；表中设计路由/实体尚未注册。C#权威编排不由原酒馆Node反代代替，AI不得取得宿主/Agent权限。DEV-AI-001可先补契约，其他按当前P1/P2依赖衔接；dev故障修复覆盖，不自动回滚。

## 1. 历史 M0–M3/P1 基线与状态（2026-10-12）

截至 2026-10-12，M0、M1、M2、M3 与 P1 的主体已部署并完成多项真实依赖验收；仍存在细项缺口。准确的构建、测试、运行状态与剩余功能以 [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md) 为准。下方任务表作为验收追踪清单，不能据模块级描述判定全部完成。

已具备：

- Vue 3/Element Plus 完整管理界面、主题、登录/启动流程、响应式布局、真实概览、个人门户和权限裁剪。
- ASP.NET Core Cookie + OIDC Code/PKCE、动态组角色映射、两小时权限快照、CSRF/Origin 防护和管理权限复核。
- Domain/Application/Infrastructure/Api/Worker/Agent/Contracts/MaintenanceHost 分层及架构测试。
- PostgreSQL/Valkey 数据层、指标、任务、审计、门户、治理、应用、数据库、备份和 Docker 事件模型。
- systemd Host Agent、Unix Socket、短时能力票据、受控 helper、稳定维护入口和核心资源保护。
- 六类数据库/缓存适配器、备份、应用生命周期、容器与 Docker 管理、计划任务、告警、配置仓库和平台诊断。

当时发布物已切换至真实工作站，当时的 `HOLD` 与预留曾不进入任务池。2026-10-13 已全部解除；当前范围与顺序以59项保留任务及10月30日酒馆/统一供应商/Live2D追加为准；当时76项仅作历史，不再据此排除工作。

## 2. 历史里程碑依赖（不是当前实施顺序）

```text
M0 工程基础
  └── M1 身份、Agent 与真实只读概览
        └── M2 安全容器管理与 Docker 自恢复
              └── M3 数据库、账号与备份
                    └── P1 应用、主机、自动化与治理
                          └── HOLD GitLab 等后续能力
```

## 3. M0：工程与契约基础

| 任务 ID | 任务 | 依赖 | 验收条件 |
| --- | --- | --- | --- |
| `DEV-M0-001` | 建立文档与契约编号 | 无 | 页面、用例、RPC、权限、模型和任务可以互相引用 |
| `DEV-M0-002` | 建立统一 Problem Details 和错误码 | 无 | API 错误包含稳定错误码与 traceId，不泄露内部异常 |
| `DEV-M0-003` | 建立请求关联与审计上下文 | M0-002 | HTTP、Job、RPC、日志和审计共享 traceId/actor |
| `DEV-M0-004` | 建立 EF migration 基线 | 无 | 可从空数据库迁移；生产代码无 `EnsureCreated` |
| `DEV-M0-005` | 建立测试容器与集成测试基座 | M0-004 | PostgreSQL/Valkey 集成测试可重复运行并清理 |
| `DEV-M0-006` | 定义 Agent protobuf v1 和兼容测试 | 文档契约 | 生成 C# 客户端/服务端代码，未知主版本被拒绝 |
| `DEV-M0-007` | 建立敏感字段日志过滤测试 | M0-003 | 密码、Token、私钥和产品密钥不会进入日志/审计快照 |

完成门槛：解决方案 Release 构建、单元/集成测试和前端 lint/test/build 全部通过。

## 4. M1：身份、Agent 与真实只读概览

### 4.1 身份与权限

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M1-001` | 实现管理员组配置与解析 | 使用稳定组 ID；组不存在时启动诊断明确失败 |
| `DEV-M1-002` | 实现当前用户 DTO 和字段级权限 | 普通用户响应不含主机、容器、数据库敏感字段 |
| `DEV-M1-003` | 实现 2 小时 Authentik 权限快照 | 到期重新校验；禁用退出、移组降权；失败默认不提升权限 |
| `DEV-M1-004` | 建立授权策略和管理 API 测试 | 每个管理端点都有管理员、普通用户、匿名三类测试 |
| `DEV-M1-005` | 实现个人/公共门户模型与 migration | 无本地用户表；按 Subject 隔离个人门户 |
| `DEV-M1-006` | 实现门户 API 与页面 | CRUD、排序、并发冲突、URL 校验和普通用户路由可用 |

### 4.2 Agent 只读基础

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M1-010` | 新建 `WhaleDeck.Agent` .NET Worker 项目 | 独立 systemd 服务，不依赖 Docker 运行 |
| `DEV-M1-011` | 配置 Unix Socket、peer credentials 和签名能力 | 无 TCP 监听；未授权本地进程调用被拒绝 |
| `DEV-M1-012` | 实现版本/能力/健康 RPC | API/Worker 能检测兼容性与 Agent 离线 |
| `DEV-M1-013` | 实现主机、网卡、磁盘和系统信息 RPC | 与实际 Linux 数据一致，路径和敏感信息受控 |
| `DEV-M1-014` | 实现 6 秒指标流 | CPU、内存、网络、磁盘 I/O 有采样时间和设备稳定 ID |
| `DEV-M1-015` | 实现 Docker 只读查询 | Engine、容器、镜像、网络、卷、日志、统计和保护标记可用 |
| `DEV-M1-016` | 制作 Agent systemd 安装与升级脚本 | 权限、目录、Socket 和日志策略正确，可幂等执行 |

### 4.3 指标与概览

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M1-020` | 创建资源注册、指标、任务基础 migration | 日分区、索引和约束符合数据模型 |
| `DEV-M1-021` | 实现指标采集/批量写入/14 天清理 | 6 秒采样不产生日志风暴，分区清理可验证 |
| `DEV-M1-022` | 实现 Valkey 心跳与概览快照 | `noeviction` 下所有临时键有 TTL，丢失后可重建 |
| `DEV-M1-023` | 实现普通/管理员概览 API | 普通响应只有聚合状态和门户；管理员获得完整快照 |
| `DEV-M1-024` | 前端替换演示数据 | 展示采样时间、过期、Agent 离线和最近有效快照 |

M1 发布门槛：普通用户只能访问首页和个人门户；管理员能查看真实主机/Docker 数据，但没有写操作。

## 5. M2：安全容器管理与 Docker 自恢复

### 5.1 任务与审计基础

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M2-001` | 实现 OperationJob、事件流、幂等与资源锁 | 重复提交不重复执行，同资源冲突可预测 |
| `DEV-M2-002` | 实现 Worker 租约、取消、重试和 Outbox | Worker 重启不丢任务，失败有稳定错误码 |
| `DEV-M2-003` | 扩展不可变审计模型 | 写操作、拒绝、任务和 Agent 操作可完整关联 |
| `DEV-M2-004` | 实现任务中心与进度流 | 浏览器关闭后任务继续，重新打开可恢复进度 |

### 5.2 容器生命周期

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M2-010` | 实现容器创建预检和计划哈希 | 端口、名称、挂载、网络冲突在执行前发现 |
| `DEV-M2-011` | 实现创建/复制/启动/停止/重启/删除 RPC | 类型化 DTO，无 CLI 字符串，核心容器操作被拒绝 |
| `DEV-M2-012` | 实现容器列表、详情、日志和统计页面 | 断线、限流、脱敏和大日志边界有测试 |
| `DEV-M2-013` | 实现容器创建页面 | 环境变量、端口、卷、网络、资源、健康和重启策略可配置 |
| `DEV-M2-014` | 实现删除和批量操作确认 | 默认保留卷/镜像，受保护资源自动跳过 |
| `DEV-M2-015` | 实现镜像拉取与清理预检 | 仅批准 Registry；清理显示预计空间和引用关系 |

### 5.3 Docker 设置与稳定入口

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M2-020` | 部署宿主机稳定入口 | Dashboard 仍容器化；Docker 重启时新访问可见维护页 |
| `DEV-M2-021` | 实现维护状态文件和前端加载态 | 显示阶段、等待时间、失败原因并自动重连 |
| `DEV-M2-022` | 实现 Docker 配置读取、合并和原生校验 | 白名单字段可改，未知字段保留，配置错误不重启 |
| `DEV-M2-023` | 实现持久化重启与自动回滚 | API/PostgreSQL 离线不丢任务，失败恢复旧配置 |
| `DEV-M2-024` | 配置 `live-restore`、健康检查和核心保护 | Docker 重启尽量不中断容器，核心资源不能从普通页破坏 |

M2 发布门槛：管理员可以安全管理普通容器；故障注入测试证明 Docker 配置错误、Docker 重启和 API 重启均可恢复控制面。

## 6. M3：数据库、账号与备份

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-M3-001` | 注册六套数据库/缓存实例 | 外部 ID、保护级别、NVMe/HDD 路径和健康可发现 |
| `DEV-M3-002` | 实现 PostgreSQL 适配器 | 数据库、角色、权限、密码轮换和连接管理有集成测试 |
| `DEV-M3-003` | 实现 MariaDB 适配器 | 数据库、用户、Host/权限语义正确 |
| `DEV-M3-004` | 实现 SQL Server 适配器 | 数据库、Login/User、角色和连接管理正确 |
| `DEV-M3-005` | 实现 MongoDB 适配器 | 数据库用户、角色和连接管理正确 |
| `DEV-M3-006` | 实现 Valkey ACL 适配器 | Valkey 9/7.2 能力差异明确，不暴露任意命令 |
| `DEV-M3-007` | 实现一次性凭据交付 | 明文不持久化、不进日志/审计，刷新页面不可重看 |
| `DEV-M3-008` | 实现数据库和账号管理页面 | 使用引擎特定表单，不伪装统一能力 |
| `DEV-M3-010` | 建立备份策略/记录 migration | 周期、保留、HDD、压缩、校验和容量阈值可配置 |
| `DEV-M3-011` | 接入现有检查与备份脚本 | Agent 使用注册资源 ID，不接受任意路径/脚本 |
| `DEV-M3-012` | 实现立即备份、取消、校验和清理 | 不完整文件清理、容量拦截和失败审计可验证 |
| `DEV-M3-013` | 实现数据库/备份页面 | 状态、容量、策略、记录、错误和任务进度完整 |

M3 发布门槛：六种服务的能力矩阵明确；创建账号、权限、轮换和备份经过真实容器集成测试。数据库恢复保持不可访问。

## 7. P1：应用、主机、自动化与治理

### 7.1 应用与自动更新

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-P1-001` | 实现轩辕热门数据抓取和缓存 | 后端规范化 Top 6，失败使用最近有效缓存 |
| `DEV-P1-002` | 建立现有模板解析和安装计划 | 不建立第二套模板格式，差异和依赖可预览 |
| `DEV-P1-003` | 实现安装、启停、更新、重装和卸载 | 数据卷保留明确，失败清理和回滚可验证 |
| `DEV-P1-004` | 实现应用详情与更新历史 | 关联容器、网络、卷、日志和配置摘要可追踪 |
| `DEV-P1-005` | 实现 `autoupdate=true` 策略 | 标签、版本范围、维护窗口、依赖顺序、重试和回滚同时生效 |

### 7.2 主机与安全计划任务

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-P1-010` | 实现 systemd/journald 页面和 RPC | 仅白名单操作，日志查询有边界 |
| `DEV-P1-011` | 实现系统更新和待重启状态 | 周日 20:00 timer 可见，更新不自动重启 |
| `DEV-P1-012` | 实现管理员主机重启流程 | 二次确认、任务排空、自动重连；无关机按钮 |
| `DEV-P1-013` | 实现类型化计划任务模型/Worker | 无任意命令字段，冲突和超时策略有效 |
| `DEV-P1-014` | 实现计划任务页面 | 启停、下次运行、手动执行和历史可用 |

### 7.3 平台维护、配置与告警

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-P1-020` | 实现平台自检与诊断包 | 覆盖核心依赖，输出脱敏且有大小/时效限制 |
| `DEV-P1-021` | 实现自身更新计划和兼容检查 | 不可逆 migration 会阻止自动更新 |
| `DEV-P1-022` | 实现核心更新和失败回滚 | 稳定入口始终可用，核心容器不走普通自动更新 |
| `DEV-P1-023` | 实现配置仓库状态与快照 | 批准目录、差异和敏感检查可用 |
| `DEV-P1-024` | 实现受控提交/推送 | 固定 Git 参数，提交 SHA 和失败原因可审计 |
| `DEV-P1-025` | 实现告警规则与状态机 | 活动、恢复、确认、静默、去重和历史正确 |
| `DEV-P1-026` | 实现告警与审计页面 | 筛选、关联资源/任务和导出边界正确 |

### 7.4 Authentik 用户与 SSO

| 任务 ID | 任务 | 验收条件 |
| --- | --- | --- |
| `DEV-P1-030` | 实现 Authentik 用户/组只读目录 | 不建立本地用户资料副本 |
| `DEV-P1-031` | 实现用户创建、更新、禁用代理 | Authentik API 是唯一写入目标，操作完整审计 |
| `DEV-P1-032` | 实现 SSO 应用目录 | Provider、回调、状态和错误可诊断 |

## 8. 历史 `HOLD` 清单（新版已纳入任务池）

旧基线曾排除容器终端、数据库恢复、文件管理、防火墙/网络写操作、外部告警渠道、GitLab 部署与同步；2026-10-13 已纳入新版 P0–P5，开发空间另补 P3-13–P3-18。实施仍先同步权限、RPC、模型和威胁分析；以下旧里程碑完成描述不得当作这些新增任务的验收。

## 9. 每个任务的完成定义

- 业务规则在 Application/Domain，Controller 只做传输，Infrastructure 只实现端口。
- Nullable、分析器、格式和架构测试通过。
- 有正常、拒绝、冲突、依赖失败、取消/回滚和权限下降测试。
- 涉及数据库时包含可回滚 EF migration 和迁移测试。
- 涉及 Agent 时包含 Unix Socket 授权、资源保护、幂等和重启恢复测试。
- 涉及前端时包含加载、空、错误、过期、无权限、暗色、响应式和减少动画状态。
- 日志为有界结构化 JSON；高频指标和成功轮询不写 Info 日志。
- 文档、API 契约、运行配置示例和安全说明同步更新。
- Secret 不进入 Git、日志、审计、截图快照或测试固定数据。

## 10. 发布验证命令

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build

cd web
corepack pnpm install --frozen-lockfile
corepack pnpm lint
corepack pnpm test:unit
corepack pnpm build
```

每次 Agent 或宿主机 helper 发生兼容性变更后，仍必须在 Linux 工作站执行 systemd、Unix Socket、Docker 故障注入、Docker 重启和核心容器回滚的端到端验收；高风险的主机重启和系统更新只在明确维护窗口执行。
