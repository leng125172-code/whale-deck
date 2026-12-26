# 试恢复提交中断后会留下什么

`32ef8a38` 把配额声明和目录分配凭据改为先同步匿名文件，再链接到最终文件名。链接前进程退出，目录里没有半写的声明。链接后退出，重试会核对原声明中的任务和目录 inode。目标已存在时不覆盖。

## 怎么复测

使用一次性无网卡虚拟机，另加一块空白 virtio 测试盘，序列号设为 `WD_CLAIM_QA`。在虚拟机内准备启用了 project 和 quota 的 ext4，把它以 `prjquota` 挂载到 `/mnt/wd-claim-test`。只允许存在 `lost+found`。测试会设置项目配额，结束后销毁测试盘，不能复用业务盘。

在虚拟机内以 root 从仓库根目录运行，保持 Python 断言开启。

```sh
cd deploy/validation
WHALEDECK_TEST_PARENT_MNT="$(readlink /proc/self/ns/mnt)" unshare -m python3 -B -W error::ResourceWarning -m unittest \
  test_development_archive_operations test_development_archives test_development_storage \
  test_development_retirement_execution test_development_retirement_operations
python3 -B validate_restore_claim_native.py
```

探针在文件同步后、目录同步后分别终止子进程。随后核对首次中断未发布文件、第二次中断留下的唯一声明及其 inode，再用同一声明绑定 256 MiB 配额。普通用户应能分配 4 KiB，申请 257 MiB 应收到 `EDQUOT`。

## 第一次运行

Ubuntu 26.04.1 amd64、KVM、无网卡。157 项回归全部通过。初版探针直接用拥有配额豁免权限的 root 分配 257 MiB，写入成功，超限断言失败。复测采用已有归档验收脚本的普通用户写入函数，保留 root 所有的试恢复目录，只给 UID 65534 一个继承项目号的测试子目录。

该测试直接调用宿主存储模块。安装版面板发起试恢复、服务权限、重启接续和实体工作站仍需分别验收。

## 普通用户复测

同版虚拟机重新创建空盘，157 项回归再次通过，无跳过。两次 SIGKILL 后，重试沿用项目号 1400000015 和同一份声明。普通用户分配 4 KiB 成功，257 MiB 返回 `EDQUOT`。本机 `deploy/artifacts/claim-native-32ef8a38/` 保存两次结果、探针和校验值，临时磁盘已删除。
