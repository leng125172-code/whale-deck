# 安装实例地址统一配置与真实身份服务验证

2026-12-11。落实“参考1Panel，任意满足支持条件的主机可独立安装并部署应用”的地址部分；本记录不签收完整新机安装、HTTPS或全部P0–P5。完整范围仍为59主任务、272ST、6PET、16供应商/Live2D门槛及最终可部署master。

## 使用与兼容

根安装器支持`--host HOST`及可选`--external-host HOST`，也可通过`WHALEDECK_INSTALL_HOST`、`WHALEDECK_INSTALL_EXTERNAL_HOST`提供。首装默认面板HTTP 8080、身份HTTP 8081；未指定第二入口时两入口可使用同一主机。HOST可为具体IPv4、IPv6或ASCII域名，不含协议/端口/路径。无明确参数时只读检查活动网卡与本机路由，选择唯一有效地址；歧义或没有网卡时在依赖部署/凭据生成前要求明确参数。路由查询不发送探测包或改变接口。无VNIC离线验收须明确提供来宾预期入口，不猜原工作站IP。

```bash
# 两种模式应使用同一准确发布包与其完整摘要；这不是已发布包的下载地址。
sudo bash whaledeck-install.sh --online "$release_url" --release-sha256 "$release_checksum" --host "$panel_host"
sudo bash whaledeck-install.sh --offline /path/to/whaledeck-release.tar --release-sha256 "$release_checksum" --host "$panel_host"
```

`instance-addresses.py`共享一个有界schemaVersion=1公开配置：内/外PanelOrigin和内/外Authority。自定义面板与身份可使用不同域名、协议和端口；Authority必须为对应的`/application/o/whaledeck-internal/`或`/application/o/whaledeck-external/`路径。拒绝重复字段、通配/未指定地址、作用域IPv6、userinfo、查询片段、控制字符、非法端口及超限输入。配置URI合法不意味着域名、路由、TLS或证书已实测。

已有私有`.env`优先：仅用不执行内容的解析器读取四项地址，限制私有普通文件、大小、所有者、链接和读取期间变化；不读取或输出其他凭据。原地址/凭据保持，冲突的首装host参数被拒绝。旧`.env`没有PanelOrigin时按其Authority主机及原面板8080端口推导兼容入口；自定义反代入口须显式配置PanelOrigin，不能据此猜HTTPS。环境或公开JSON可用于首装高级配置；旧私有文件存在时以它为准。没有提供独立改址迁移产品，不用重装参数默默重定向现有实例。

解析结果贯通初始Authentik origin、两应用的精确回调/登出回调/启动链接、私有运行环境、API Host白名单与门户入口。独立面板origin参与API internal/external选择，比较scheme/host/port，避免身份域名与面板域名不同时选错客户端。API仍不公开核心端口，使用固定内部身份回连；保留BFF/Origin/CSRF及原身份授权约束。

宿主安装器将公开issuer原子写入`/etc/whaledeck/instance-addresses.json`，root:whaledeck/0640，只含Maintenance OIDC配置，无密码/令牌。目录和已有文件验证后才替换，内容相同不重写；不覆盖带自定义未知字段的文件。MaintenanceHost启动加载该文件，并保持显式环境变量、命令行优先级。公开配置文件写入仅在私有临时目录以当前用户进行单元验证，本轮未修改真实主机该路径。

独立安装脚本内嵌相同地址解析器，在线/离线共用同一流程。示例不再固定工作站双IP。旧实例Compose缺少新变量时仍保留原兼容fallback；新环境显式写入实际入口。固定双文件系统/注册路径和采购载荷amd64限制尚未由这批代码解除。

## Authentik凭据生命周期

宿主wrapper把同一个共享解析器源码和受控provision正文一起送入固定`ak shell`，不在容器内复制或临时替换产品模块；应调用`provision-authentik.sh`而非单独执行正文。输出只进入0600私有文件，终端不打印凭据。

配置/凭据生成在Authentik数据库事务内完成；全部八项输出经安全格式检查后才提交，提交后才打印到私有流。重复执行复用客户端和令牌。签名证书回退现按实际模型`key_data`字段查找有私钥证书；真实2026.8.3镜像复现旧`private_key_data`不存在后修正，保留失败证据。

令牌轮换读取当前两provider和现有有效非过期API token，只更换token key；不改应用标题、启动链接、人工补充回调、provider作用域/subject/issuer/签名证书或组。轮换路径跳过初始setup和展示/branding同步。数据库事务内异常可以回滚key变化；数据库已提交而宿主私有文件尚未替换、管道回复丢失等跨系统中断恢复不在本次证明范围，不声称分布式原子轮换已完成。

## 实际验证

| 检查 | 结果与边界 |
| --- | --- |
| Release编译 | 0警告/0错误；1924源码/配置与8程序集在最终验证前后逐份SHA256保持 |
| 后端单元 | 6329/6329；包括Maintenance公开配置及显式优先级 |
| 完整集成 | 1266通过、58需要专用环境而跳过、0失败；跳过项不转记通过 |
| 真实PG/Kestrel | 438/438，零跳过；双CPU私有Unix socket依赖，网络关闭，结束前服务仍健康且无OOM，结束后自有容器/socket清理核实 |
| OIDC专项 | 38/38，含四组真实API可执行进程/回环发现（双IP、域名、IPv6、面板/身份分域）；不是签名BFF登录或新安装验收 |
| Python平台回归 | 117/117，含15项新地址解析、私有文件、原子公开配置、接口选择和shell wrapper检查；假Docker单元不算真实服务 |
| 安装器契约 | 34/34，含独立脚本；不实际安装系统包或修改宿主 |
| 相关门禁 | 宿主12、CI分片10、范围10，共32通过；Python编译、Bash语法通过 |
| 许可 | 五项嵌入许可在四组件输出的20份副本逐字匹配 |
| 真实Authentik | 固定2026.8.3镜像和固定PG，实际`ak server`创建自己的完整数据库并通过健康检查；14阶段186.247秒通过，包含一项预期拒绝，详见下文 |

真实身份验证器为[validate_instance_authentik_addresses.py](../../deploy/validation/validate_instance_authentik_addresses.py)。要求现有固定镜像及新建空的私有证据目录，不拉镜像、不联网、不暴露端口、不访问已有部署或用户。身份容器只读、移除capabilities、NoNewPrivileges、2CPU/1GiB；PG使用私有tmpfs和Unix socket。生成的仅为隔离测试账户。凭据只留内存，保存摘要和结果；自有资源最终清理。

```bash
mkdir -m 700 /path/to/fresh-private-evidence
python3 deploy/validation/validate_instance_authentik_addresses.py --evidence-directory /path/to/fresh-private-evidence
```

实际阶段覆盖：服务自身建库/健康、强制自定义签名证书回退、双入口初始配置、重复执行凭据与元数据不变、加入人工回调和展示修改、只轮换令牌且元数据不变、注入会导致输出校验拒绝的合成客户端值、在令牌更新后触发拒绝并验证整个数据库事务回滚。拒绝阶段退出1是预期，整体验证退出0。公共解析器+provision实际执行源码SHA256：`5e598bf636bc9e99b6aec824e46bae6d40d5d6bd738eddce003707431acb3598`；整轮日志SHA256：`3c90a560a39bf8bce1cbe277f74a9b49d072854bae97519ebe29ad4993e440ce`。

早期验证的直接Django迁移缺少服务自身管理表、旧证书字段错误和缺install_id三次失败均保留；最终改用真实`ak server`启动，不手工补表冒充完整运行。首版验证器多行字节串缩进缺陷发现后明确中止（130），清理资源并保留原脚本；修正验证器后另开新目录完整重跑。未放宽产品授权、事务或运行预算。

最终单测/专项/集成/原生TRX摘要依次为`5143cec1385d79b3f7bffd8d4d92cfc6eff05fb8df9d9cd96ed468a66ee43411`、`570e570a8ff46d27cf3be72beeb78dca9e72ab330d682d7d8c1b81907dc904fb`、`744aa9e0a83f240fe1b3346691c1bf0142e4740895a8ad56b91c83be22b2cc6e`、`646af5959e62ad1e0da4dcfaff45af07be27553dc2c5082577bd104d28f1ce0f`。14个原工作区无关文件保持，未代为提交。

新准确CI、完整包、干净在线/实际无VNIC离线首次/重放/独立重启、完整签名登录与应用业务、物理工作站及master仍待。旧396版本KVM证明不覆盖本批；支持矩阵、可配置存储、资源与架构一致性继续实施。

## 同一准确源码的新发布包与新地址清洁来宾实际启动

准确产品746c36d6565f45b5db9ba227641efa3b2f4f8b08、数据库平台5b7ffaf3e9216e47ccab956dadef12f900891e07的新完整构建实际退出0。后者包含120ebcd的首次迁移准备修正及模板目录可达性修正；不是当前依赖仓库旧main已发布的声明。隔离准确检出构建，正常NuGet审计保持，宿主包缓存只读；工作区其他14文件未进入构建。

独立复核739个归档文件的成员、大小与SHA256，708宿主文件，API/Worker/Migrator/Gateway/Agent/MaintenanceHost实际运行的六份build-info，及全部18项许可在三容器中的54份副本。采购单真实原生镜像和固定50308de3源码快照保持。归档2531205120字节，SHA256：`acf852d2b5828b0686ee346069fedff17313c7e21065a2adcd13136a85a001e4`。独立安装脚本与归档一同生成、正式校验器通过；Git bundle的master/main仅为该候选包固定引用，没有提升真实远端master/main。

同一干净Ubuntu26.04 amd64基础镜像（原SHA256 28e6cfe7保持）、16vCPU/32GiB、无桌面直接QEMU/KVM。新主机名及双入口与开发工作站不同；两模式模板保留原服务、六组件、Runner、采购镜像、Agent可达性、数据/凭据保留与OIDC检查，增加公开issuer文件权限、API panel origin/Host及该文件重复/重启保留。离线首装明确host参数，虚拟机始终无虚拟网卡；在线、离线分别首次/重复/独立重启，超时和容量门槛保持。

验收驱动及26个脚本/TLS摘要已独立核对，在线首次来宾实际进程/cwd/启动标识及无桌面参数已确认，整轮仍在运行。后续阶段包括离线进程真实性必须再据实时证据核对，不能因脚本写有-net none就声称已执行。网络入口通过回环传输及配置Host检查，不冒称外部DNS、物理网络或签名BFF业务已验证；当前仍是原双文件系统布局。无桌面QEMU不自动出现在virt-manager，状态、串口和查看说明已保存在本机私有验收目录。

本段仅签收准确包构建与独立校验、来宾实际启动，不签收干净六阶段或通用存储；[存储贯通清单](PORTABLE_STORAGE_INTEGRATION.md)继续实施。真实应用业务、物理工作站、完整目标和最终master保持。

## 新地址清洁验收：首轮QA重启失败与只修QA后的重跑

746c36d6、同包acf852d2的新地址首轮在线及实际无VNIC离线的首次、重复四阶段通过；两次独立重启均因新增QA检查仍读取首启/mnt/release介质上的instance-address-proof.py而退出2，整轮driver退出1并正常关机。四实际来宾均已结束、26脚本/TLS保持、原基础镜像保持；原四日志/元数据保留。大磁盘在停止后逐份复制与双端SHA256核对归档，原路径以链接保留，没有删除验收数据。

修正版只将该检查脚本在首次执行前安装到来宾/usr/local/lib持久位置，并在后续阶段从该位置执行；保持同一准确产品/依赖/包、请求、断言、超时和容量门槛。新实例从相同原始干净Ubuntu26.04基线重跑，26脚本/TLS冻结、16vCPU/32GiB。在线首次、重复及独立重启已完整通过；两原始日志SHA256为`77d64242f79a5acbc7ce44f6ad0fa00e96db9e56df8442d890e9c6c5a2996c00`、`3b4fb3c1b05c8989660f40599d6786645e4ff7bcda6da0098f64698a23f829e7`。离线首次已直接核对实际QEMU进程/cwd/启动标识及-net none、无-netdev，仍在运行，离线全三阶段未签收。本轮产品仍固定746c36d6，仓库位置改造、应用业务、通用存储与实体机另验。

准确746及文档后继021的CI已各首次13/13、完整原始1235、1266集成/58专用跳过和6329单测独立通过，详见[完整浏览器CI](CI_BROWSER_SUITE_COMPLETENESS.md#完整覆盖修正后的准确ci已通过)。

## 同版新地址清洁在线与无网卡离线六阶段全部通过

只修QA后的746c36d6/数据库5b7ffaf/归档acf852d2整轮实际退出0，在线与实际无VNIC离线各首次、重复、独立重启全部通过。四次实际来宾启动均记录，最终四原进程结束且正常关机；26脚本/TLS与原始干净基础镜像摘要保持。原首轮driver1及两个重启QA错误不覆盖。

独立复核每模式18次OIDC响应，共36次；在线最长700ms、离线最长759ms，原12秒客户端预算保持。每模式15行实际组件JSON（API/Worker/Migrator/Agent/MaintenanceHost各三次）均为准确产品；Gateway版本由同一冻结实际校验器每阶段读取并比较。每模式三次公开profile/权限、采购镜像身份、Agent管理根、Runner缓存、服务/数据库、数据与私有凭据摘要保留检查通过。

四原始串口SHA256依次为：在线首次/重放`77d64242f79a5acbc7ce44f6ad0fa00e96db9e56df8442d890e9c6c5a2996c00`，在线重启`3b4fb3c1b05c8989660f40599d6786645e4ff7bcda6da0098f64698a23f829e7`，离线首次/重放`c2e9626f6414eb3c85a16e46128f0114e7f0ecc042e96afdc5cb28a29013295b`，离线重启`0aaa11e02b4451db3c325a9bc6debe8c8d30d6e54333c6e03ad91a1631182c67`。

本段签收准确746版本的新地址安装六阶段。实际无VNIC已在两次离线启动时记录，首次另有独立实时进程/cwd/启动标识/命令行核验，重启也独立复核同一进程身份与无网卡参数。Root仓库路径820改造、自定义存储/账户、签名BFF完整业务、应用真实业务和物理工作站继续分别验收；最终master尚未提升。
