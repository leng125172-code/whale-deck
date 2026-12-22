# 采购单生成器安装包测试

## 30d6e83d 在线首装和备份

12 月 22 日，在线安装的虚拟机通过了网站发布、HTTPS 证书更换和采购单首装。浏览器保存了采购清单，下载并核对了 Excel 文件。

点击“立即备份”后，测试程序在 40 秒内没等到提交响应。原脚本在确认框出现前就开始计时，无法判断请求是否发出。新版脚本分别检查备份计划、确认框和提交响应，遇到超时会停下，不会自动再提交一次。备份和恢复仍待验收。

### 复测时打开网站目录失败

第二轮通过了 HTTP 网站发布、下线和重新发布。准备 HTTPS 网站时，两个目录都已创建，随后 `GET /api/v1/files/roots` 用时 5.914 秒，返回 500。测试在上传首页之前停止，未进入采购单备份。

从关机后的测试盘读取 API 日志，确认出错的是 `GetCapabilitiesAsync`，gRPC 状态为 `Cancelled`。原客户端 5 秒后取消请求。新版只查询文件能力，Agent 无需为此访问网站运行环境。旧 Agent 仍可返回完整能力列表。超过 5 秒时由 gRPC 返回超时，API 按服务暂不可用处理。缺少必要能力仍拒绝访问。

已在 Unix 套接字测试新旧响应、能力缺失和超时。安装包复测还需从网站目录继续验证到备份和恢复。

## 92b91277 容器重建

2026 年 12 月 21 日，从 [Ubuntu 26.04 amd64 安装包](../PORTABLE_HOST_INSTALLATION.md#92b91277-安装包)取出采购单生成器的 7 个文件。用包里的镜像建库，写入测试订单，再重建容器。重建后订单内容和修订号都保留了，重建前后均能导出 Excel。另两份测试工作簿也能下载。

SQLite 完整性、外键和原始数据副本检查通过。服务只监听本机回环地址，错误的 Host 和 Origin 均被拒绝。测试结束后复查过 Docker，临时项目的容器和网络都已移除。

这次用独立的 Compose 项目和合成数据，没读生产采购单。还要从安装后的 WhaleDeck 面板完成备份、试恢复和下载。

| 文件 | SHA-256 |
| --- | --- |
| [测试脚本](../../deploy/validation/verify_purchase_release_business.py) | `582be7073d66c6439f473b816281c5a98bf4d92386800cfb31139504d1e9492f` |
| 本地测试回执 | `8e06da8a4dfeb8eabd71c0f4f3f854c1dc7e406ed63a7ee58eab92e46b299bc4` |

## c1935e63 安装包

2026-12-10，使用准确Whale Deck发布c1935e639c533c32dab66b97dc7cf76c57f62ec3的实际档案，验证随包采购应用。该档案739文件、2527866880字节，SHA256为`515c566ee26d17efed73ed3fe14f74c47c1c50c08741fba0c989311a061396f0`。先由发布校验器完整验证，再只复制固定七文件采购载荷并逐文件核对。对应原生镜像`sha256:94aa41dcfa5e97e403e5f576d2bf22d779c246aea326cca8e543cb48822526ae`，源码清单SHA256为`50308de335ba16b7eab38fa21f9af2ef77b295af93647139e2cb533d6f29165a`。

验证器`deploy/validation/verify_purchase_release_business.py`使用普通用户与独立Docker项目。数据库由随包实际应用的setup初始化，包含应用自带的参考模板；本轮提交的清单和两份下载工作簿为合成输入，没有读取原生产SQLite、备份或历史工作簿。初始化容器禁网、只读、移除全部capability、启用NoNewPrivileges、限制内存/进程，并使用与配方相同的16MiB临时目录；只挂载新建私有QA目录。

实际执行归档内prepare.py，SQLite在线备份后按归档内Compose启动应用。核对完整镜像ID、实际UID/GID、只读根、capability/NoNewPrivileges以及仅IPv4回环端口。真实HTTP检查健康、首页、数据库结构图、物料与BOM表；错误Host和写入Origin返回403，拒绝后历史保持。合法清单写入后核对标题、数量与实际XLSX内容，并验证两份准备工作簿的下载内容。

随后force-recreate，独立确认容器ID确实改变，再读取完整清单与版本，要求与重建前完全相同；重新生成XLSX并检查已保存标题。停止容器后实际SQLite的integrity_check、foreign_key_check和保存行核对通过。源数据库主文件与两份工作簿的字节摘要、源数据库完整逻辑摘要保持，源WAL没有写入。

首次QA初始化缺少可写临时目录，实际openpyxl保存失败；独立禁网只读容器复现没有可用临时目录，记录保留。补齐与真实配方相同的tmpfs后，第二轮在最终源目录检查处失败：SQLite只读连接会创建共享内存及空WAL协调文件，目录全文件摘要把它们误当业务改动。实际观察为32768字节SHM与0字节WAL，没有修改产品备份逻辑；验证器明确只允许这两个协调文件，同时检查主文件、工作簿、完整逻辑内容与WAL无写入，其他文件变更仍拒绝。两份原失败回执和日志保持false，不回填。

修正后完整真实流程退出0，最终回执passed为true。验证器SHA256为`582be7073d66c6439f473b816281c5a98bf4d92386800cfb31139504d1e9492f`，回执SHA256为`4de02c1913035d59def227c86141ebd621ba8e7dfaad10b41e736ae8ad27f1a0`；独立复核源码匹配，以及私有业务容器、网络和初始化容器均不存在。私有QA目录保留数据库、工作簿、载荷和回执，原服务未切换。

复验需要已准备好的完整发布档案及全新私有输出目录：

```bash
python3 -W error::ResourceWarning deploy/validation/verify_purchase_release_business.py \
  --release /path/to/release.tar \
  --sha256 515c566ee26d17efed73ed3fe14f74c47c1c50c08741fba0c989311a061396f0 \
  --output /path/to/new-private-qa-directory
```

这份证据覆盖随包采购镜像、配方和准备程序的真实业务及容器持久性，不是干净操作系统安装、无网卡离线安装、Whale Deck网页托管、Agent生命周期或实体机生产切换验收。`workstationDeployment`与`whaleDeckUiAcceptance`均保持false。完整采购交付与59主项及全部酒馆/供应商/Live2D门槛继续，master未提升。

## 已安装管理链验收准备

新增`installed_purchase_fixture.py`与`installed_purchase_application.mjs`，准备在独立无桌面QA来宾中验证已安装应用目录、真实页面发现、Worker/Agent任务、重启/停止/启动及有预检计划的重部署，再核对容器身份和清单/XLSX。夹具只允许虚拟机内root运行，宿主普通用户执行已确认拒绝；只创建全新的专属夹具及固定采购安装目录，不读取或迁移生产采购数据。初始化和业务写入都调用随包实际运行时，保存清单的POST只允许尝试一次。

页面helper已通过Node语法检查，夹具已通过Python编译与宿主拒绝检查。它们尚未取得真实安装态执行回执，以上仍是待执行的验收准备，不算页面或Agent已经通过。计划使用独立合成Authentik管理员及普通用户，并核验管理员当前组撤权；不得复用真实工作站人类凭据或把账号密码写入日志。

随后产品固定c1935e63、QA固定618da753的独立基线升级来宾已实际启动：16vCPU/32GiB、无桌面、受限虚拟网卡。独立核对QEMU3282195及启动标识/cwd、后台驱动独立session与宿主监督进程接管、全部冻结脚本摘要保持；启动前70GiB与运行20GiB门槛保留。宿主普通用户对setup/write/inspect/cleanup四种夹具调用均明确拒绝；页面helper亦通过无未定义变量检查。专属真实Authentik身份、应用目录及页面/任务闭环仍在准备与执行，尚无通过回执。此轮非干净安装或无NIC离线，不替代并行的干净矩阵。

## 已安装管理链实际失败与父目录修复

上述来宾最终退出1并正常关机，准备程序失败于浏览器启动之前，页面与Agent业务未通过。独立副本确认apps归Agent所有但父目录root:root/0700使其无法穿过；只在诊断副本赋予服务组父目录search后，同一原prepare成功，源数据库字节保持。原失败盘校验归档保留，不回填。安装器最小权限修复及93项平台、跨用户原生证据见[托管父目录](MANAGED_APPLICATION_PARENT.md)，新包与真实管理验收仍待。

QA提交618da753自己的[CI 48554530911](https://github.com/leng125172-code/whale-deck/actions/runs/48554530911)已全13作业成功；六份原始浏览器日志独立核对139/152/151/159/166/157，共924通过。它不替代上述实际失败或新产品修复的CI。
