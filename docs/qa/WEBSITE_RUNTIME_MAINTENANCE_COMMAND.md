# 本机网站实例明确维护命令

P3-01继续active。[恢复执行器](WEBSITE_STOPPED_RUNTIME_RESUME.md)新增安装包入口
`/usr/local/libexec/whaledeck-site-runtime.py`，由宿主安装器以root:root/0750安装。
它仅用于该主机已登记、具有原Ready收据、正常退出且内容仍完整的原网站实例。
它不新增HTTP/RPC能力，不是应用通用容器启动器。

## Root操作

以下命令在已安装相同候选的Root终端执行，计划保存在Root私有目录。
先检查计划中原操作、容器、网络、拓扑，以及当前Root登记和资源登记的摘要。
`ConfirmationSha256`绑定整个有版本的计划，两个写入命令都必须显式提供该值。

```bash
umask 077
python3 -I /usr/local/libexec/whaledeck-site-runtime.py plan > /root/site-resume-plan.json
cat /root/site-resume-plan.json
```

核对后将完整64位`ConfirmationSha256`填入`confirmation`变量，再执行明确恢复：

```bash
confirmation='替换为已核对计划中的ConfirmationSha256'
python3 -I /usr/local/libexec/whaledeck-site-runtime.py resume \
  --plan /root/site-resume-plan.json --confirm "$confirmation"
```

如果响应丢失或明确返回失败，保留原计划，先只读核对：

```bash
python3 -I /usr/local/libexec/whaledeck-site-runtime.py observe \
  --plan /root/site-resume-plan.json
```

只有实际运行身份、原发布及HTTP完整核对通过，Observe才返回RunningVerified或
Completed。RunningVerified仍保留Prepared意图；核对原计划后可明确完成：

```bash
python3 -I /usr/local/libexec/whaledeck-site-runtime.py complete \
  --plan /root/site-resume-plan.json --confirm "$confirmation"
```

complete和已完成的历史重放不会再次启动容器。NoRecord仅表示没有这次尝试记录，
不表示容器不存在。无法核对的失败保留意图和拒绝，不应删除意图、重新生成收据或
用另一个计划掩盖失败；尚未提供已准备但未形成可验证运行结果的显式弃置流程。

## 输入和权限

Root入口只接受绝对路径、Root所有、单硬链接、0600或0640、1–8192字节的普通文件；
逐级拒绝父目录别名和非Root或可写目录，也拒绝FIFO、目录、输入别名及未知字段。
不会chmod或收养调用者文件。读取前后检查元数据及长度，把原字节放入封印匿名内存
文件，再切换实际NSS分配的whaledeck-agent UID、whaledeck主组及其已登记辅助组。
不以Root运行Docker，也不写入临时计划文件或扩大Agent sudo规则。

固定Agent二进制和父目录必须为Root保护对象；命令只执行固定路径和有限动作。
传给Agent的环境固定，不继承调用者配置、凭据或路径。独立CLI在WebApplication
创建前执行，不创建、删除或重新绑定Agent socket；只加载固定的本机Root登记。

Agent重新核对版本、字段/重复键/空值、全部摘要和确认摘要，再核对当前Root登记
完整字节、源目录、权限及原实例。计划阶段不创建目录/锁或启动容器，执行与后续
只读/明确核对均沿用私有锁、持久意图及不重复启动契约。

## 验收状态

候选Release零警告/零错误，完整单元6622零失败/零跳过；其中13项新增检查完整
确认绑定、版本、重复字段、未知字段、空值和输入界限。独立Root容器16项真实私有
文件/确认拒绝检查通过；首轮容器移除DAC读取能力后无法遍历只读源码挂载的失败
保留，随后仅在该自有容器恢复读取能力，测试与产品规则保持。

33998984的website-runtime-native首次CI在运行主机发布前被旧QA固定45源码断言
拒绝；此前原生发布阶段已通过。原始失败日志保留，不重跑改写。新校验器冻结全部
Sites源码、要求关键原实现/恢复/维护文件存在并拒绝重复，继续逐文件摘要核对。
候选实际47源码的原生发布整轮通过：IPv4/IPv6同端口HTTP10、运行拒绝7、内容
拒绝7、Root登记拒绝20和辅助进程强杀-9恢复；三进程0、7个精确容器及4个网络
均独立确认不存在。不将这个独立组件本身称为完整安装包验收。

首轮正式命令COW `site-install-diagnostic.lmkvl3bg`在调用维护命令之前，由QA
假定停止服务后socket仍存在而退出1。systemd已移除RuntimeDirectory；原盘及日志
保留，控制器0不记为来宾成功。仅修正QA兼容原socket不存在，并核对CLI不创建它；
产品源码及其余1378份冻结来源保持。
其中`site-install-diagnostic.f1eib599`的首次正式命令整轮已通过，第二次QEMU退出0，
但QA单元输出仅进journal，串口没有验收收据，因此第二轮结果保持未知。补上QA单元
的journal+console输出后，新副本重新执行完整两轮；不拼接称原第二轮已通过。

最终`site-install-diagnostic.8279r5og`完整首次/独立再启动两轮均通过，两个来宾
脚本及两个QEMU控制器实际退出0。1379份冻结来源/备份、485份媒体输入与原失败
底盘固定元数据全部独立核对，实际QA脚本与版本化文件摘要一致。两份串口日志中的
实际boot ID分别为49ca187ae7404462bdfbee648710af9b和9ce1708a196047bab783d54971f9ca2a。

首次真正安装Root包装器及相同候选Agent后，通过16项Root输入矩阵、冻结计划两次
只读一致、未尝试完成拒绝、错误确认及修改登记摘要拒绝、明确恢复、无写重放、
调用者环境忽略和CLI未创建socket。不同UID的非Root客户端不能执行包装器。
在第二次受控停止/恢复中，Docker实际启动后扣留响应，整组辅助进程实际SIGKILL/-9；
新进程保留Prepared字节、只读核对、明确完成及迟到重放通过，原StartedAt保持。
扣留路径启动计数1，全部测试保持原容器、网络、原发布字节和Root登记。

该同一磁盘第二次启动后，Docker自动恢复原容器，manual-stop标志为false；
原网络、发布、全部私有恢复记录及Root文件保持。实际不同UID Agent RPC、宿主及
内部HTTP、原发布收据、环境文件和未改的生产systemd单元再次核对通过。
observe/complete/resume三个已完成入口均核对Completed且不改私有记录，原计数仍1。
两次关机均在成功/退出0之后出现cloud-init final socket BrokenPipeError；保留原日志，
只记脚本及控制器成功，不将cloud-init整段改记成功。

本机平台安装310与发布归档44项亦通过。此前只读计划57f68fc3的各八个首次CI
已闭合，主CI13/13、前端1557/浏览器1256/单元6600/集成1305及63专用跳过，
20份原始日志独立重算。33998984主CI亦首次13/13，单元6609/集成1305及63专用
跳过、前端1557/浏览器1256及安装器310/44/585/871通过；另六个专用工作流通过，
runtime专用失败按前述保留，不能记为八个工作流全绿。本批准确新提交CI仍待。

准确新提交CI、完整同版在线/无网卡离线新包、真实身份/BFF/Worker、实体机及
59/272ST/6PET/16/master全部继续。
