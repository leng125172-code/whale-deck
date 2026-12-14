# 网站证书：保存与管理

证书已接入数据库、管理 API 和网站页面，可以导入、自签名、查看、替换和删除。保存证书不会修改网站的访问方式。站点 HTTPS 绑定、信任及吊销验证、到期告警、续期和 ACME 尚未接通；P3-03 仍未完成。这部分新代码尚未进入完整安装包。

管理逻辑见 [WebsiteCertificateManagement.cs](../../src/WhaleDeck.Application/Sites/WebsiteCertificateManagement.cs)，存储见 [WebsiteCertificateRepository.cs](../../src/WhaleDeck.Infrastructure/Persistence/WebsiteCertificateRepository.cs)。管理入口为 `/websites` 中的证书区域。

## 保存、权限与恢复

证书按用户归属保存。操作要求有效 BFF 登录及当前管理员身份，保存提交前再次检查；管理员不能借此读写其他用户的证书。API 和页面仅返回公开信息，私钥不提供下载或回显。

私钥沿用服务端 Data Protection 密钥库加密，并与所属用户、证书编号、版本和公开材料摘要绑定。换错绑定或无法解密时显示“密钥不可用”，不会当成未配置而覆盖。实现依据为微软的 [purpose 隔离说明](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/consumer-apis/purpose-strings?view=aspnetcore-10.0)。

创建、替换和删除都带操作编号及预期版本。相同用户和登录下的同一次请求返回原记录；冲突请求拒绝。证书变更、公开操作记录和审计在一个事务中保存。删除移除私钥密文，保留公开记录；重放旧创建请求不会恢复已删除的密钥。

导入请求在最多 2 MiB 的内存缓冲中读取，不使用会写入临时文件的请求缓冲。缓冲用完清零，页面提交后清空私钥输入。响应丢失时先查询原操作记录；暂未查到不表示写入一定失败。用户手动重试仍使用原操作编号，导入重试须重新输入私钥。

每用户最多 200 张活动证书。所有留存证书链合计限 16 MiB；普通操作记录限 2,048 条、16 MiB。另保留最多 200 条删除记录的空间，总记录最多 2,248 条、48 MiB，避免普通记录已满时无法移除私钥。达到普通上限会拒绝新增保存，不自动删除历史或证书。当前没有清理和归档入口。

## 已有检查与测试

代码见 [WebsiteCertificateMaterial.cs](../../src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs)，测试见 [WebsiteCertificateMaterialTests.cs](../../tests/WhaleDeck.UnitTests/Application/WebsiteCertificateMaterialTests.cs)。

导入接受 PEM 证书链和一把未加密的 RSA 或 EC 私钥。最多 16 张证书，证书文本最多 1 MiB，私钥文本最多 16 KiB。密钥须匹配，RSA 限 2048–8192 位，EC 限 P-256、P-384 和 P-521。重复证书、顺序不符、叶证书为 CA 或用途不符均拒绝。加密 PEM 和 PFX 暂不支持。

自签名可选 RSA-2048/3072、ECDSA P-256/P-384，有效期 1–825 天。域名按 IDNA 规范化，也可使用明确的 IPv4/IPv6 地址。域名检查使用 SAN，不回退到 CN；通配符只匹配一层。过期、尚未生效或域名不匹配时返回固定错误码。

导入成功只说明材料可读取、私钥匹配及结构检查通过。证书链的签名、吊销和受信任状态尚未验证，`TrustValidated` 保持 `false`。不会联网下载证书、修改系统信任库或决定谁有权绑定站点。

JSON 仅包含公开信息，异常不附带原始输入或私钥。服务端可导出 PKCS#8 字节供后续加密保存，调用者用完须清零；这个方法不提供浏览器下载接口。

上一阶段的 29 条证书测试及完整 6,653 条后端单测通过、零跳过，覆盖四种生成算法、导入往返、名称规范化、过期、错误用途、弱密钥、格式和长度限制、私钥不匹配，以及释放对象后的行为。真实 TLS 探针另用临时测试 CA，在回环地址完成 RSA/ECDSA 的域名、IP 通信和错误域名拒绝，共六项通过；客户端只信任该临时 CA，没有修改系统信任库。这是 TLS 组件测试，尚未部署网站 HTTPS。

保存功能的独立 PostgreSQL 与 HTTP 测试共 36 条通过、零跳过，见 [原生测试](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteCertificateTests.cs)和[运行脚本](../../deploy/validation/validate_website_certificates_native.py)。数据库测试使用独立、非超级用户角色，实际执行旧版升级及正式迁移，确认重开密钥库、并发替换、跨用户/登录拒绝、提交前撤权回滚、损坏密钥状态、删除和历史重放。

原生轮次还通过真实回环 Kestrel、BFF Cookie、正式仓库与 PostgreSQL 完成保存、读取、原请求重放、操作记录查询、跨用户拒绝、撤权拒绝和删除，并直接核对私钥密文、操作记录和审计。其他 HTTP 运输测试使用记录型仓库。身份目录仍是测试替身，不代表真实 Authentik 安装态验收。

当前通过记录为 `website-certificates-native.4ycxr8rs`，控制器和实际测试进程均退出 0。它还覆盖了普通记录填满后的删除：测试显式加入合成公开历史，使总量达到 2,048 条；新增保存被拒绝，私钥不变，删除仍可完成。

网站及证书的生产构建浏览器测试共 20 条通过、零跳过，包括 320/1440px 明暗主题、保存/替换/删除、权限拒绝、响应丢失后查询及重新输入私钥重试原操作。截图复核发现首轮窄屏表格操作不便及段落间距过大，改为卡片并缩小间距后重测通过。源码已纳入完整浏览器清单，实际收集 1,263 项、无重复或遗漏；收集结果不等于全部用例已执行。

完整后端单测 6,653 条通过，整集成 1,312 条通过、64 条专用依赖测试跳过。随后仅扩测试夹具以加入正式 HTTP/SQL 组合，重新执行上述 36 条专项并全部通过。单测共享的三个程序集与原生测试实际使用的程序集摘要一致。

先前通过轮次 `ds_7t1me`、`vsqgs_wq`、`4ts_ddbd`、`rfntwbam` 分别保留。未知 JSON 字段名会在框架校验错误中回显的问题已由合成输入复现；现改为模型绑定前拒绝未知字段，并返回固定错误。迁移生成格式、新增测试的编译/分析器错误、缓冲测试误以为内部数组可公开读取，以及首轮 Vue 事件表达式错误均保留。修正缓冲测试时保留了缓冲不公开的限制。

第七轮 `m_4i7je6` 的实际测试退出 0，但外层工具返回 143，该差异原样保存，未改记为 0。只读复核重新检查了 1,920 份源码、七个程序集、36 条 TRX 结果及自有容器已删除。后续第八轮同时验证了 HTTP 与正式仓库，另有独立输入及结果记录。

## 新迁移加入后的旧网站回归

`ee4f8014` 的证书专项 CI 通过，旧网站专项为三条通过、一条失败。失败点把“发布计划迁移是最后一条迁移”写死；证书迁移加入后，这个前提不再成立。现改为按稳定名称定位对应迁移，继续实际检查原发布历史的降级保护。新证书测试也按名称定位，避免同样的问题。

证书迁移另补了非空保护：只要还保存着证书或操作历史，就拒绝降级删除表。原生测试在私钥仍存在且历史已满时尝试降级，确认失败后私钥和原迁移保留。

首次合并测试为 39 条通过、一条失败，原因是新断言错误地要求多条迁移整体回滚。[EF Core 10 使用逐迁移事务](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/managing)：尝试退到更老的迁移时，后面的空证书表可能已被移除，随后才由旧发布历史的保护拒绝。测试现在检查这个中间状态，在独立测试库中明确向前恢复，再检查原发布数据及记录没有变化。没有把空后续迁移也记成自动回滚。

修正后的合并测试包含原四项网站草稿/发布元数据与 36 项证书、HTTP、输入检查。`website-certificates-native.74mgfzny` 和最终 `website-certificates-native.e2yfqlzr` 均为 40 条通过、零跳过，控制器和实际测试进程退出 0。五个数据库各由非超级用户角色所有，使用同一个无网络的自有 PostgreSQL；原失败记录 `sbvax4js` 及 GitHub 作业日志保留。此轮仍不代表安装态或 HTTPS 发布已验收。

## 浏览器 CI：清空输入早于请求记录

`ee4f8014` 的主 CI 另有一条证书浏览器测试失败：页面已清空私钥，测试随即要求请求数为一，但夹具当时尚未记录请求。原日志只能确认这个先后顺序，没有记录当时 CSRF Token 的具体状态。

修正后的测试显式等待 CSRF 前置，先检查私钥已清空且请求数仍为零，再放行前置步骤。看到页面进入“结果未知”后，才检查请求数为一；原有结果查询、禁止重复提交和私钥不入浏览器存储的检查保留。没有增加固定等待、生产超时或自动重试。

本机生产构建的证书与网站 20 条测试重新通过。原 GitHub 失败作业日志为 `certificate-ee4-browser-ci-failure.log`，本机重测为 `certificate-csrf-final-browser.log`。`502a8cea` 的八个专项 CI 已全部通过，其主 CI 和后续修正提交的结果分别核对。

首轮编译遇到分析器错误，修正了常量属性的写法。首轮 TLS 探针因拒绝连接后未关闭客户端而超时，保留退出 134；修正探针的关闭顺序后通过，15 秒超时未调整。首次完整单测使用仓库外输出目录，三个旧测试因此找不到相对路径下的 Python 文件，结果为 6650 通过、3 失败；该记录保留。随后使用仓库常规输出目录，完整 6,653 条通过，测试进程退出 0，原三个测试未修改。

私有原始记录为 `certificate-material-{first,second,third,full-unit}.log`、`certificate-material-standard-full-unit.log`、`certificate-native-tls-{first,second}.log` 和 `certificate-native-tls-second.json`。

实现采用 .NET 的 [PEM 导入](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.createfrompem?view=net-10.0)与 [SAN 域名匹配](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.matcheshostname?view=net-10.0)，另加输入及资源限制。后续继续网站绑定、续期和安装态测试。
