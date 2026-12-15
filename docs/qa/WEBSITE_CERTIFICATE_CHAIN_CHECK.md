# 证书链检查

证书详情已新增“检查本机信任”，API 和页面已完成源码测试。检查结果分别显示面板服务的系统信任和本地吊销缓存，不修改证书，也不表示所有客户端都信任它。已验收的 `94971aec` 安装包不含这项功能，新版尚未打包实装。保存时的 `TrustValidated` 仍为 `false`。

## API 与页面

`GET /api/v1/websites/certificates/{id}/inspection?expectedVersion={version}` 只接受一个指定版本参数，沿用管理员策略及 `no-store`。服务在检查前后核对当前登录、权限、所属用户和证书版本；替换或删除会返回 409。公开材料损坏返回 503，不返回检查报告。

[公开材料读取](../../src/WhaleDeck.Infrastructure/Persistence/WebsiteCertificatePublicReader.cs)直接投影活动证书的公开列，不读取 `protected_key`，也不依赖私钥解密。两次查询分别读取已提交数据，已有数据库事务时拒绝执行，避免旧事务快照掩盖换证书。检查结果不写回数据库，不新增 Agent 操作或系统信任根。

页面同时显示签发链和吊销状态。私钥不可用时仍可检查；关闭详情、刷新、操作证书、退出、切换账号或管理权限失效会取消请求并清除结果。晚到结果及证书 ID、版本、指纹不匹配的结果不会显示。

2026-12-15，新增业务单测 20 项、检查相关单测共 37 项通过；HTTP 回归 56 项通过。独立 PostgreSQL 回归共 69 项通过、零跳过，保留原 58 项并新增 11 项。实际数据库测试覆盖私钥无法解密、SQL 不读取私钥列、他人证书拒绝，以及检查期间通过 HTTP 提交替换后拒绝旧结果。

前端新增 30 项单测，全量 1,594 项通过、零跳过。格式、两种 lint、类型和生产构建通过。针对网站、证书及 HTTPS 的生产预览浏览器回归 34 项通过、零跳过、零重试，其中新增 7 项；320/1440 像素明暗四张截图已查看。浏览器使用受控接口数据，API 使用受控身份；这些测试不代替安装后的 Authentik 登录业务。

首轮 HTTP 构建因测试常量数组的分析规则失败，修正后通过。首次前端专项为 14 项通过、13 项失败：测试钩子返回了 mock 函数，被当作清理函数调用；改为无返回值后通过。原生 PostgreSQL 首次为 68 项通过、1 项失败，原因是测试拦截器误暂停了创建阶段的统计查询；限定为公开材料查询后，69 项通过，原超时和产品逻辑未放宽。首次 lint 缺少 mock 类型参数，补充类型后通过。原日志均保留在私有测试目录 `chain-inspection-api-ui`，两轮数据库测试目录分别为 `website-certificates-native.seblyds6`、`website-certificates-native.36d0b_e_`。

## 组件行为

组件检查服务器证书的用途、签名、有效期和本进程的系统信任根，另行读取本地吊销缓存。输入只接受公开证书，不读取或解密私钥；附带的签发者证书不会自动成为信任根。原材料解析的大小、数量、名称、用途和私钥匹配检查保留。

结果包含检查时间、证书指纹、系统链是否受信任、链错误、吊销结果及构建出的链指纹。没有足够的吊销缓存时返回 `Unknown`；链受信任不能代替吊销结论。报告明确标记未检查主机名、未执行联网检查，不能据此宣称所有客户端都信任该证书。

链构建关闭 AIA 下载，吊销使用 `Offline` 模式。微软文档分别说明了 [AIA 下载开关](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy.disablecertificatedownloads?view=net-10.0)和[只使用缓存的吊销模式](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509revocationmode?view=net-10.0)。手动联网检查另走 POST 接口。

全量后端单测 6,760 项通过、零跳过；集成回归 1,339 项通过、66 项需专用依赖而跳过。解决方案构建零警告、零错误。独立检查确认数据库测试的 1,979 份源码及七个受测程序集保持不变，前端源码、测试和产物共 768 份文件记录校验值。`134e2025` 的 10 个工作流、主 CI 13 个任务已通过；`fef23d34` 的 8 个工作流通过，Worker 与主 CI 失败：新增浏览器文件漏加分片清单；TLS 测试把随机签名中偶然出现的 `pem` 当成泄露；独立 Worker HTTP 测试宿主漏注册新增服务，构造控制器时失败。已补清单与测试宿主注册，并改为递归检查 JSON 字段名及实际 PEM 标记，修正后，10 项分片契约测试及 1,277 项浏览器收集通过，分片无遗漏或重复；真实 SQL/Worker/UDS/Nginx 链路、附加的只读检查接口和 69 项原生证书回归均通过，原超时与权限保持。新提交的 CI 尚待验证。

## 早期组件测试

2026-12-15，相关单测 46 项通过，其中 17 项为新增检查；全量后端单测 6,740 项通过、零跳过，解决方案构建零警告、零错误。集成回归 1,328 项通过，66 项因需专用依赖而跳过，未计作通过。相关单测覆盖篡改签名、过期和未来证书、缺少签发者、重复或不匹配的链、CA 与客户端证书拒绝、输入上限、取消和结果只读。

[测试程序](../../deploy/validation/CertificateChainCheckProbe/Program.cs)使用真正的 .NET/OpenSSL 链引擎，在 5 个独立容器中检查：

| 条件 | 结果 |
| ---- | ---- |
| 临时根只配置给当前测试进程 | 链受信任；吊销缓存不足，仍为 `Unknown` |
| PEM 附带根证书，但进程不信任它 | `UntrustedRoot` |
| 受信任根签发的过期证书 | `NotTimeValid` |
| 证书签名被修改 | `NotSignatureValid` |
| 缺少签发者，证书含 AIA 地址 | `PartialChain` |

测试证书携带本容器回环地址的 AIA 和 CRL URL。五轮检查的监听器收到的连接均为零。另一个准备容器只生成公开证书文件，私钥未落盘。所有容器均已删除；临时根仅通过各进程的 `SSL_CERT_FILE` 提供，没有写入宿主信任库。

容器使用已存在的 `94971aec` API 镜像作为 .NET 运行环境，只读挂载新组件的测试程序。镜像没有重建或更改版本，也未将这项组件测试记为新版产品的安装验收。私有目录 `certificate-chain-native.yujlqxot` 保存源码与二进制校验值、每轮退出码和输出；独立记录为 `certificate-chain-component-independent.json`。

另已提供[自动检查脚本](../../deploy/validation/validate_certificate_chain_native.py)，并在 `certificate-chain-native.0s10m3ab` 用同五项检查验证通过。它要求本地不可变镜像 ID，不拉取镜像；容器以构建文件所属用户运行，只能写入新建的测试目录。发布测试程序后，可按以下方式运行，其中变量分别指向测试程序输出目录、已有结果目录和含 .NET 10 的 Linux 镜像完整 ID：

```bash
dotnet publish deploy/validation/CertificateChainCheckProbe/CertificateChainCheckProbe.csproj \
  --configuration Release --output "$chain_probe_dir"
python3 deploy/validation/validate_certificate_chain_native.py \
  --image "$chain_runtime_image" --publish-dir "$chain_probe_dir" \
  --output-root "$chain_results_root"
```

首次构建因四个常量属性及一个返回类型的分析规则失败，修正后通过。首轮测试有一项夹具缺少 PEM 分隔换行，45 项通过、1 项失败；补上换行后 46 项通过，输入检查未放宽。首次容器使用 UID 0 且去除了所有 capabilities，无法读取 UID 1000 的私有构建目录；改为文件所属 UID 1000 后通过，目录权限未改。原失败记录均保留。

另已新增[完整 CRL 核验组件](WEBSITE_CERTIFICATE_CRL_CHECK.md)，验证签名、适用范围和序列号，已接入手动联网检查。

## 尚未完成

新版安装包及安装后的登录业务尚未验证。公网 CA 测试、发布时拒绝已撤销证书、ACME、续期及到期提醒仍待实现。
