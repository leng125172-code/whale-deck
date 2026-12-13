# 网站私有RPC与真实Worker执行链

本批继续P3-01：将确认任务、实际后台Worker、Infrastructure客户端、受限私有UDS和
登记的主机网站运行实例连接，实际执行Nginx发布并将原生收据写回SQL。静态网站的
生产安装注册、公开BFF/Vue、真实Authentik、独立已安装服务、Cookie/Origin/核心网络、
拓扑变更及显式恢复/原所有者失效接管仍须完成。整个阶段和完整目标保持进行中。

## 固定运行绑定和有界协议

新增独立protobuf协议，仅有GetBinding、Apply和Inspect。GetBinding请求为精确schema1
两字节正文，从当前实际运行实例返回非敏感资源ID、内容根ID、实例、拓扑、分配和
保护监听；不返回宿主目录、镜像或用户。客户端重建规范运行绑定及保护策略，包含
128项完整分配上限，并拒绝任何分配占用保护监听，即使该端口尚无已发布站点。

Apply/Inspect携带固定操作/幂等键、站点/修订、一次租约、Subject/原BFF绑定、版本、
动作、请求SHA及前后完整规范清单。原批准的当前草稿版本独立保留：Unpublish可以
引用版本1的已发布修订，同时批准停用时的当前草稿版本为5；不能从发布修订猜版本。
两端重建命令ID/SHA、站点变更边界、代际及服务端固定分配。

每份清单按UTF-8字节限制4MiB，请求总上限8MiB+32KiB，返回上限32KiB；端点配置
同样的传输上限。Apply槽位1个，Inspect/GetBinding共享2个读取槽位，超限明确拒绝。
所有监听/IP、受保护端口、实际镜像、UID:GID、宿主路径和Docker对象均来自服务端
已登记实例；请求不能选择这些部署参数。

能力凭证绑定精确方法和整个protobuf正文SHA，单次nonce、最长60秒、恰好一个能力头。
当前客户端使用55秒能力、Apply 50秒/Inspect 30秒/GetBinding 15秒截止，超时保留
不确定结果。旧方法签名、不同正文、重复能力头、错误方法、过期或重放nonce拒绝。
调用检查点再次核对正文和凭证时效，并沿用实际内核UDS UID/GID策略。

`WebsitePublicationRpcHost`只能由服务端就绪运行实例工厂创建。能力仅在实际内容根和
运行身份当前有效时以协议102声明；未注册的Agent仍不声明网站能力。当前生产Agent
Program只设置Linux传输大小选项，尚未自动映射网站服务或创建运行实例。生产工厂
必须使用默认UID 0的注册元数据解析；QA的显式本机所有者参数不作为生产默认。

## 永久正文绑定与恢复读取

主机在第一次Apply进入原生配置事务前，先在原私有状态目录保存
dispatches/操作ID.json，绑定schema、操作、所有者、原登录、命令SHA和完整正文SHA。
目录0700、文件0600，沿用所有者/别名/单链接检查、进程及文件锁、原子替换和fsync，
容量4096且不自动清除。改租约、改批准正文或改所有者后，不能用同一操作查询或重放。
已有原生收据却缺少正文绑定时不自动领养。

Inspect不创建正文绑定；没有绑定时返回Unregistered，仅表示未观察到匹配登记。
已有绑定才查询同一操作的原生收据。有未决日志或未登记时，SQL写入栅栏保留；
不在普通查询中调用Apply、reload、restore、discard或显式观察确认。真正的永久
“未开始”丢弃及未决日志恢复仍须独立授权确认流程。

## Worker和生产事务设置

Worker从SQL联合校验主机活动意图、Registered计划、原Subject/登录、请求SHA及任务
状态。Queued只允许一次StartConfirmed；Executing/Unknown只允许Inspect恢复读取。
每轮从主机读取当前绑定并与已批准绑定精确比较，在领取、派发和写回前核对当前
管理员与BFF会话。失去原登录或权限时保留栅栏，未实现的接管流程不由后台猜测。

新增后台服务每15秒检查一次，失败最多每分钟记录一次固定无敏感信息告警。默认
Websites:Enabled=false；关闭时不领取任务。通用outbox处理器排除
WebsitePublicationRequested，只有专用发布完成事务收尾该类消息。

真实复现了此前专项遗漏的生产配置：Npgsql EnableRetryOnFailure(3)会拒绝直接开启的
用户事务。草稿写入、两种一致性读取和发布元数据事务现放入EF执行策略，每次尝试
仍在原SQL串行锁内核权、提交前再核权并清理本次跟踪实体。Root RPC始终在已提交的
Start之后、EF事务及其重试之外。执行中的任务不能因数据库重试或租约到期重做主机。

## 真实依赖验证

实际Worker批次website-worker-native.0g1e5knq控制退出0：

- PostgreSQL18.6实际应用数据库所有者，无superuser/createdb/createrole/replication，
  正式EF迁移及生产相同的DbContextPool/EnableRetryOnFailure(3)。数据库仅有私有
  Unix socket、network=none，无宿主端口；768MiB/1CPU/128PID、只读根和全capdrop。
- 实际运行WebsitePublicationWorker后台循环，经生产客户端、真实HTTP/2 UDS、内核
  peer策略及生产主机发布器驱动实际Nginx，再以原生收据提交SQL任务、发布修订、
  主机代际和outbox。未确认底层意图不领取；关闭、撤销管理员及移除原登录均在
  Apply前拒绝。第一任务一次发布成功，完成任务不会再次派发。
- 第二任务在主机已持久化收据之后，实际Abort UDS响应连接。SQL仍为Executing、
  保留活动意图和旧已发布版本；真实HTTP已经可见目标站点。停止该Worker后启动
  新Worker，只经Inspect原收据完成SQL。Apply调用总数严格为2，恢复前后主机状态
  文件逐字节保持；Inspect实现不执行reload。3条实际HTTP覆盖两个目标名及旧名移除，
  同时核对真实登记目录内容和代际响应头。
- 1356份后端/协议/项目/SQL/探针/控制来源及备份重新计算SHA，实际运行脚本与仓库
  嵌入脚本匹配；准确两个容器和一个网络已再次确认不存在。独立证据为私有QA的
  site-rpc-worker-native1-independent.json。

该SQL链中的Worker与Kestrel位于同一受控帮助进程，通过真实UDS及生产客户端交互。
身份目录为受控实现，BFF会话使用生产MemoryBffSessionStorage，由测试创建并受控
恢复原绑定；不代表真实Authentik登录、跨独立服务共享会话、注销后自动恢复或实际
安装后的独立Agent/Worker容器。上述适用边界保留，不能记为完整生产部署。

另有最终原生主机批次site-runtime-provision-native.c4wfrxs3实际退出0：11项RPC拒绝，
实际错误GID的内核连接拒绝；主机先保存Applied收据后扣住RPC响应，帮助进程真正
SIGKILL -9，新进程只读同一完整请求和收据，状态文件保持。原10条IPv4/IPv6宿主HTTP、
7运行拒绝、7内容拒绝、4登记适配器拒绝、实际错误挂载inode，以及root所有0640/
组0750/源2770非root读取均保留。40份来源/控制/备份复核，准确7容器4网络再次确认
不存在；独立证据为site-rpc-host-final-independent.json。新GetBinding另有单次签名、
精确schema与未知字段拒绝单元用例，完整Release单元实际6568通过、零跳过。

最终元数据批次website-drafts-native.djwbgtyl实际退出0，4项通过、零跳过，包含启用
生产重试的计划/一次执行与显式夹具收据恢复测试；46来源/备份、控制和报告摘要已
复核，准确自有数据库容器再次确认不存在。完整整合集成另行实际退出0，1277通过、
63项依赖跳过、零失败；这些跳过不转记原生依赖通过。原14份无关工作文件逐字节保持，
最终master未提升。

首次私有RPC批次eoniqat6通过11拒绝/服务强杀恢复，但尚无当前GetBinding/读取槽位/
实际Worker链，不沿用为这些后加内容的证据。最新正式元数据及整合集成另核准确报告。

## 保留失败

生产重试复现批次website-drafts-native._t_xxfea实际3通过/1失败，控制退出1，失败原文为
NpgsqlRetryingExecutionStrategy不支持用户事务，发生于首个草稿写入。原来源、日志和
TRX保留，准确容器已清理。只修事务边界后5y16qa5j整组4项通过、零跳过；实际Worker
整链同时使用生产重试设置验证，不将旧无重试专项的成功解释为生产设置成功。

首次私有RPC探针构建CA1416，Linux类型的大小选项在所有平台可达；改为Linux分支，
不扩大平台声明。Worker构建CA1711，接口Queue后缀不符合契约，改名WorkSource。
实际Worker探针构建CA1828，使用Count比较零，改为!AnyAsync保持同一断言。
三次构建实际退出1、未执行对应运行场景，原失败日志均保留。

## 后续交付门槛

补生产注册配置与默认root所有元数据工厂、实际独立Agent/Worker及共享BFF会话/真实
Authentik角色；将显式未开始丢弃、未决观察确认及原所有者失效后的重新授权/接管
接入受控流程。继续网站草稿/计划/发布/状态与恢复的BFF API和Vue，并验真实
Cookie/Origin及核心网络隔离，然后纳入准确发行包和在线/实际无VNIC离线首次、重复、
重启、实体机验收。59主任务、272 ST、6 PET、16供应商/Live2D及可部署master全部保持。
