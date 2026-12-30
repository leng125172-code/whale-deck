# 试恢复中断后能否接着写

在断网的 Ubuntu 26.04.1 KVM 虚拟机里，写到一半断电后，原文件保留了 65,673 字节。重启后只补写了 983,159 字节，文件 inode 没变，重复执行也没有改写文件。

## 断电测试

使用 `deploy/validation/validate_workspace_restore_vm.py`，基础镜像 SHA256 为 `28e6cfe70a195c262710462f8047639f7948b48adcb4a3f1417fe1a53850ab6d`。每次断电都丢弃系统盘，换一张新系统盘，重新挂载原运行盘和备份盘。测试程序核对两次启动标识不同，原任务记录摘要一致。

| 参数 | 中断点 | 重启后的结果 |
| --- | --- | --- |
| `--power-cut --partial-file` | 文件写到 65,673 字节 | 续写原文件，校验通过 |
| `--power-cut` | 1,048,832 字节已写完，尚未确认 | 补写 0 字节，复核后完成 |
| `--power-cut --cleanup-cut` | 取消后刚删掉第一个文件 | 拒绝未授权清理，重新授权后继续，释放配额 |

以上三项直接调用宿主存储模块。每项都检查源数据不变、配额限制生效、测试盘卸载和临时文件删除。证据在本机 `deploy/artifacts/restore-transport/` 的 `partial-`、`ack-`、`cleanup-` 日志。

## 调度与权限

提交只接受任务 ID 和已验证的归档请求。执行与恢复还必须带上提交回执的摘要。签名绑定方法和请求内容。查询不能授权写入，丢失执行回执时也不能自动换任务重试。

宿主把备份盘挂为只读。提交时需要分配项目配额，执行和恢复时只能查询配额。复制阶段只给本次任务日志和暂存目录写权限。若 systemd 将开发目录单独挂为可写，先验证挂载源、设备和根目录，再核对暂存目录所在的挂载。

首次运行因来宾脚本语法错误而中止，已在制作镜像前增加编译检查。中断测试曾收到 systemd-run 的返回码 255，无法证明进程因何退出。现在由父进程直接检查子进程的 SIGKILL 退出状态。首次走宿主脚本恢复时，在查询到 Interrupted 后失败，保留了失败记录。

## 宿主命令复测

复制程序需要通过文件描述符设置私有副本的模式和时间。提交阶段继续禁止这些操作，执行和恢复阶段允许所需的 fchmod、fchown 和 utimensat，不授予 CAP_CHOWN 或 CAP_SYS_RESOURCE。复测记录见本机 `deploy/artifacts/restore-transport/metadata-*.log`。

虚拟机使用独立测试目录，按路径替换安装宿主脚本。提交、进度查询、恢复和完成后的重复执行经 whaledeck-privileged 进入 systemd。首次写入由独立测试单元调用同一传输函数，在测试文件写入并同步 37 字节后终止子进程。父进程确认 SIGKILL，查询返回 Interrupted。恢复沿用原 inode，二进制内容逐字节相等。重复执行没有改动文件 ctime。测试适配器清理副本并释放配额，源文件未变。18 份输入文件的 SHA256 均与复测时工作区一致。

Python 归档、任务及传输回归 100 项通过。.NET DevelopmentArchiveRpcTests 15 项通过，使用 Unix 套接字和测试接收端核对签名、动作、重放拒绝和回执。完整 Agent 的联调结果见下节。面板发起、任务持久化及实体工作站部署仍待验收。

## 用完整 Agent 复测

在有 KVM 权限的 Linux amd64 主机上，从仓库根目录执行。需要 .NET 10 SDK、QEMU、genisoimage、mkfs.ext4 和已核对摘要的 Ubuntu cloud image。临时目录需要容纳两个自包含发布、虚拟机系统盘增量和两块稀疏数据盘。

```sh
deploy/validation/validate_workspace_restore_rpc.sh "$CLOUD_IMAGE" "$CLOUD_IMAGE_SHA256"
```

脚本会分别发布 `WhaleDeck.Agent` 和使用正式 `AgentGateway` 的调用程序。已有发布时，可直接给 `validate_workspace_restore_vm.py` 加 `--rpc-dir`，指向包含 `agent/WhaleDeck.Agent` 和 `client/DevelopmentRestoreRpcProbe` 的目录。三组断电测试单独运行，不传这个参数。

测试只在没有网卡的来宾里创建服务账号和临时密钥。Agent 以服务账号运行，调用端以虚拟机内的 root 身份访问 Unix 套接字。提交、查询、恢复、完成后重复执行及清理后的重提走正式 RPC。初次复制由专用测试进程在第 37 字节处中断，取消、清理和释放配额也走正式 RPC。只在全部检查通过后记录 `agentRpcPassed`。测试不覆盖面板登录、数据库调度或安装升级。

### 2026-12-26 联调结果

第一次启动没有生成套接字。诊断复测记录了 systemd 退出码 200 和 Permission denied。来宾的 umask 077 将程序目录和工作目录的父目录都建成了 700。修复后只允许服务组进入这两个目录，启动前用服务账号核对程序和密钥权限。自包含程序使用单独的私有解包目录。

在 Ubuntu 26.04.1 断网虚拟机里，错误摘要被拒绝，正确查询依次返回 Pending、Interrupted、Succeeded 和 Cleaned。保留 37 字节后恢复到原文件，逐字节校验通过。重复执行没有改写文件，清理后重提也没有重建副本。5 个条目共 1,048,839 字节，源数据未变，配额已释放。两份发布程序和 19 份来宾脚本的摘要均与测试输入相符，临时盘已移除。证据在本机 `deploy/artifacts/restore-transport/agent-1798271684.log`。

## 取消、清理和释放配额（2026-12-30）

试恢复成功后，先清理副本，再释放配额。提前释放会被拒绝，副本内容保持不变。待执行的任务可以直接取消，取消后不会开始复制。旧 Agent 没有声明 `development.restore.cleanup` 时，网关拒绝这三种请求。

无网卡虚拟机用正式 Agent 和 AgentGateway 验证了两条路径。重复取消、清理和释放均可安全重试。清理后重新提交原请求仍显示 Cleaned，未重新创建副本。另一次测试在取消清理刚删除第一个文件后断电，换系统盘后核对原任务摘要，拒绝未授权清理，再继续完成清理。两组均保留源数据并释放配额。

首次联调在中断步骤以 2 退出。制作测试光盘时使用 `umask 077`，保留原文件权限会使受限进程无法读取脚本。改用 `genisoimage -r` 统一只读权限后，同一对发布程序复测通过。失败、复测和断电记录分别保存在本机 `deploy/artifacts/restore-transport/20261230-{rpc,retry1,cut}.log`。本轮未验证面板发起和数据库调度。
