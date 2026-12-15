# 证书链检查组件

已新增[公开证书链检查](../../src/WhaleDeck.Application/Sites/WebsiteCertificateChainCheck.cs)，尚未接入 API 和页面。已验收的 `94971aec` 安装包不包含这个组件，保存证书时的 `TrustValidated` 仍为 `false`。

组件检查服务器证书的用途、签名、有效期和本进程的系统信任根，另行读取本地吊销缓存。输入只接受公开证书，不读取或解密私钥；附带的签发者证书不会自动成为信任根。原材料解析的大小、数量、名称、用途和私钥匹配检查保留。

结果包含检查时间、证书指纹、系统链是否受信任、链错误、吊销结果及构建出的链指纹。没有足够的吊销缓存时返回 `Unknown`；链受信任不能代替吊销结论。报告明确标记未检查主机名、未执行联网检查，不能据此宣称所有客户端都信任该证书。

链构建关闭 AIA 下载，吊销使用 `Offline` 模式。微软文档分别说明了 [AIA 下载开关](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy.disablecertificatedownloads?view=net-10.0)和[只使用缓存的吊销模式](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509revocationmode?view=net-10.0)。受控联网吊销检查仍须实现。

## 测试结果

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

## 后续接入

接口需要按证书所属用户读取公开材料，在检查前后重新核对身份、权限和证书版本。页面分别显示系统信任与吊销结果，并在退出、切换用户或权限失效时清除结果。受控联网吊销、实际撤销证书的拒绝、ACME、续期及到期提醒仍未完成。
