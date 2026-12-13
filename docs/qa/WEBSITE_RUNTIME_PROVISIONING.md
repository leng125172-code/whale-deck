# 自有站点运行实例与真实宿主端口

本批接续[固定实例发布事务](WEBSITE_RUNTIME_PUBLICATION.md)，增加Agent侧的受控运行
实例创建、持久意图、重放、宿主地址/端口检查和真实宿主HTTP加载验证。仍未注册
DI、HTTP/RPC、Worker或Vue入口，未修改默认资源或默认授权；这份证据不签已安装
网站中心、真实BFF权限链、LAN/企业网络或完整P3。

## 实例、路径与意图

`SiteRuntimeProvisioning`仅接受明确注册的SiteHost/ControlPlane资源，必须显式允许
site-runtime-create和site-publish。根来自注册资源、已有的本Agent UID私有0700
实际目录；镜像必须是已存在的不可变sha256 ID、实际Linux架构匹配，不隐式拉取。
运行UID/GID必须非root，UID与私有根所有者一致，不绑定开发机1000或固定主机目录。
启动脚本作为Agent程序集资源随publish输出携带，落盘时逐字比对；挂载CSV正确转义
空格、中文、逗号和双引号，不把注册路径拆成Docker选项。

完整分配绑定请求摘要、操作UUID、注册根、镜像、运行身份、端口拓扑和脚本摘要。
实例创建只分配运行时，不把草稿路由生成成当前站点；初始配置只有私有健康监听。
进程内门闩与跨进程锁和配置发布共用，构造/初始化也参与门闩，避免同进程多个句柄
破坏文件锁的串行化。已有其他实例、文件状态或同名容器/网络均拒绝接管。

先做镜像、名称、本机地址、受保护监听、Docker配置/实际端口及原生socket绑定预检；
完成授权复核后，fsync持久意图才开始写配置、创建网络/容器和启动。每取得确切ID
先保存，网络创建后和容器创建后均再次授权复核。任何已越过意图边界的失败/取消/
撤权保持Unknown和原意图，拒绝同操作/新操作盲重试，不自动删除或重新创建。
只读观察不解除意图；用户可恢复的显式确认/清理流程仍待完整业务入口实现。

Ready回执只证明该准确运行实例已经启动并核对私有健康，须另行发布网站。Ready持久
完成后，同操作只核对准确实例/网络并返回原回执，不重建、不重启、不覆盖内容。
同操作改变拓扑、镜像/身份等输入或换操作UUID均拒绝。已有分配可重用来移除站点，
新增/删除端口、运行镜像更新和实例替换尚待受控生命周期；不能删除旧目录重新安装
来替代这条产品能力。

## 网络与实际加载

每实例一个独立入口bridge，显式IPv4 NAT、禁同桥容器通信、默认发布地址为回环，
但每个实际端口仍显式指定IP。只连接该自有网络，不接入控制面/数据库网络，也不
使用host/PID/IPC共享或挂载Docker socket。网络标签/操作/ID、唯一容器端点、实际
容器ID/标签/镜像/身份、精确只读挂载、环境、PID1、配额及日志配置均再次检查。
资源保持128MiB/0.5CPU/64进程、16MiB tmpfs、1MiB单文件日志、全部cap删除及
NoNewPrivileges，restart=unless-stopped。

入口网络的Internal明确为false；不能把它称为阻断出站或隔离宿主bridge地址。
Docker文档也说明普通internal bridge仍有宿主可达边界，见
[端口发布与internal网络说明](https://docs.docker.com/engine/network/port-publishing/)。
本组件只提供固定静态Nginx，没有任意URL代理、脚本执行或附加网络入口；代理上游
授权/SSRF、网络策略和Cookie/origin隔离继续作为公开注册前的门槛。不要把独立网络
标签当成这些策略已验。当前真实宿主入口仅验证127.0.0.1、127.0.0.2及::1；其他本机
地址可校验和配置，但LAN可达、物理网卡与IPv6外部路径不因回环通过而签收。

候选原生预检、原子切换/HUP、旧配置恢复和Unknown栅栏沿用发布事务。桥接运行时
额外核对HostConfig意图和NetworkSettings实际映射，不能只有期望端口。每份路由还
须从对应宿主IP/端口返回相同代次：HEAD、固定本机字面地址、禁环境代理/Cookie/
重定向、有界连接/头部/总时间，不探测任意外部URL。IPv6宿主到IPv4桥接的实际路径
在本轮单独访问，依赖当前Docker能力，不把它宣称为IPv6容器网络。

宿主端口保护同时读取配置与实际分配：未启动的显式端口仍保留；空HostPort只表示
尚未分配或routed映射没有宿主端口，不能猜成容器私有端口或拒绝整台主机。运行中
动态分配取实际值；范围端口有界展开。未知/超界/过大快照拒绝，不截断后默许。
受保护IPv6 wildcard按可能双栈保守保护IPv4；所有拟用socket一同原生Bind，检查活跃
宿主服务，之后Docker真正启动仍可能遇到竞争，必须如实进入Unknown。

发布失败回执新添可选固定FailureCode，旧回执缺字段仍可读。只映射允许的固定代码，
不把原始诊断、URL、Cookie、路径或异常消息写入回执。真实坏配置/运行失败/宿主HTTP
不可用因而能区分，详细错误仍不进浏览器或容器日志。

## 实际证据

最终原生批次`site-runtime-provision-native.8engk6pw`，原控制器26921实际退出0，
build/exercise/recover三个子进程实际等待均0。冻结20源及控制器并重核，独立证据为
私有QA目录site-runtime-provision-native-independent.json。

- 一个主实例正式创建/发布，从真实宿主socket完成10条GET：IPv4域名/别名、同端口
  另一域名、未知Host、另一IPv4同端口的显式默认、IPv6、隐藏路径/私密头、名称更新/
  旧名称移除，以及实际停止/启动后的访问。3份期望和实际映射均存在。
- 7个拒绝核对准确原因：核心双栈保留端口、实际占用宿主socket、预检后撤权、换操作、
  换拓扑和两类部分创建重试。原守卫用例曾只接收泛化InvalidOperationException，
  已改为核对固定错误码/UnauthorizedAccessException，避免错误原因被算成通过。
- 预检结束后实际占住端口，Docker实际启动失败；网络/容器已创建，返回Unknown，
  放开竞争端口后仍不自动启动或重建，原意图保持。另在网络创建后由测试回调撤权，
  无容器创建，Unknown保留。这里是测试授权回调，不是真实Authentik组撤权。
- 主实例Nginx真实停止/启动后核对PID和StartedAt，原回执/网络/宿主端口及已发布代次
  保持。before/after原文保存在main-process-restart.json，独立解析核对。
- 另一自有实例Ready落盘后、回复前，实际SIGKILL承载组件的.NET帮助进程，原等待码
  -9并记录PID/startTicks。新帮助进程用同操作重放，原容器/网络/回执一致，全部根
  文件摘要前后完全相同；before/after与原/新回执均保存并独立核对。这是组件进程
  强杀/重启，未冒称已安装Agent systemd服务或整机断电验收。
- 34条固定四字段访问日志，合成query/Cookie/Authorization/隐藏文件内容不泄漏。
  3个准确自有容器、4个准确自有网络结束后删除并独立确认不存在；无sudo、企业DNS/
  防火墙配置或核心实例改动。中文、空格和逗号真实用于私有注册根并成功挂载。

六操作网络none发布回归也在本次源码另跑：site-publication-native.mrn54nit、原
控制器5350实际0，11真实HTTP/6拒绝、4 Applied/1 Restored/1 Unknown，19源冻结、
准确清理均独立核对。它签原发布事务行为，不替代桥接实例的10条宿主HTTP。

## 保留的失败与签收范围

初始帮助程序局部变量遮蔽编译失败保留，未创建Docker资源。第一原生轮
`do_2gbi9`在创建前因已有容器的动态HostPort空值被错判失败，exercise等待码-6，
没有新容器/网络。修正为配置/实际两份快照并增加空值/范围/实际动态端口回归。

第二轮`o68x1pi4`运行实例启动，但真实宿主发布断言失败；现场映射未完整保存，
不只凭后续结果给该轮指定已证实根因。诊断新轮`tmglh_0e`正式记录Restored及
SITE_RUNTIME_HOST_HTTP_UNAVAILABLE：HostConfig有3映射，NetworkSettings三个均
为null。该准确轮的--internal入口不能发布宿主端口。原轮、源码、回执、现场和
准确清理保留。改用独立入口NAT桥并强制实际映射/宿主HTTP验证后，新轮通过；
未删IPv6、同端口多IP、拒绝/恢复或日志检查。

中间5vq7xzym、ny_omuez也通过，但最终端点唯一检查、固定错误码和独立重启/目录
摘要证据按上述8engk6pw单独核对，不把旧源结果迁移给新源。本批公开入口、BFF/
资源授权/capability、安装器注册根/受限写路径与镜像、实例替换/显式Unknown恢复、
Vue、Cookie/origin和真实新包/实体机均继续。P3、59主项/272ST/6PET/16及master不签完成。

最终完整Release单元6524通过/零跳过，原控制器61157实际0；集成1273通过及61专用
跳过，原控制器61018实际0。独立解析实际TRX结果行，不以Counters.notExecuted
推断无跳过；两份TRX与原生证据绑定site-runtime-provision-local-independent.json。
原14个无关工作区文件逐字节保持；新提交CI仍须首次准确源码核对。
