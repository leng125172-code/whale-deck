# Ubuntu 26 CI 浏览器依赖源恢复

2026-12-09，世界书准确提交9f82c24d的CI 48273683983中，浏览器分片4/6在安装Chromium依赖时退出100，尚未执行该分片测试。日志的runner为Ubuntu26.04.1、镜像20261129.15.1；APT本轮只读取Microsoft仓库索引，fonts-unifont、xfonts-cyrillic、xfonts-scalable、fonts-ipafont-gothic、fonts-wqy-zenhei、fonts-tlwg-loma-otf和fonts-freefont-ttf均无候选。没有取到该runner的原APT源文件，不能断言文件被删除或所有runner都相同。

原始[job失败](https://github.com/leng125172-code/whale-deck/actions/runs/48273683983/job/148198956817)保留；完整CI不能记通过。runner版本与[该固定GitHub镜像说明](https://github.com/actions/runner-images/blob/ubuntu26/20261129.15/images/ubuntu/Ubuntu2604-Readme.md)一致。没有因此降低Playwright版本、取消分片或把运行系统改为旧版本。

增加 `deploy/ci/prepare-browser-apt.sh`，仅供一次性的GitHub托管Linux runner调用，以[GitHub的环境标志](https://docs.github.com/en/actions/reference/workflows-and-actions/variables)限制执行。Ubuntu26.04 amd64先带有限重试和超时更新索引，核对全部七个实际字体候选；缺失才追加独立deb822源文件。仅使用HTTPS的Ubuntu官方resolute/resolute-updates/resolute-security、main/restricted/universe/multiverse以及本机Ubuntu archive keyring。没有关闭签名、哈希或有效期校验，不覆盖其他仓库文件；仍缺候选则明确失败。

现有Chromium --with-deps和完整六分片命令保持，新增准备步骤在浏览器依赖安装之前执行。不进入产品安装器，也不修改用户主机的软件源。脚本语法、固定源输出预览及非GitHub环境退出64已实测；真实新CI的APT恢复及全部分片仍待回执，不能用本地预览替代。

独立的9f82c24d标准宿主708项/10.0.13、四个应用镜像和Ubuntu26.04 amd64完整包732文件实际通过；数据库仍固定5b7ffaf3e9216e47ccab956dadef12f900891e07。新无桌面KVM已经从既有验收基线启动该准确包，包含Persona单选修正、备份/转换与世界书正常流程及三类账号权限；当前尚无最终业务回执。该受限网络基线升级不替代无网卡首次安装、物理工作站或模型生成。

## c39ceb79 的完整CI回执

准确提交c39ceb7939d39e11ebaff842ef024e436abd6aef的[CI 48275123891](https://github.com/leng125172-code/whale-deck/actions/runs/48275123891)最终13项全部成功，含六个浏览器分片、原生PostgreSQL/Valkey、后端、前端检查、安装器、维护Socket及汇总。第4分片日志确认准备脚本实际执行，先刷新已有Azure Ubuntu官方源后七个字体候选均出现，Chromium依赖安装及该分片测试成功；本轮没有触发追加源分支，不宣称该分支已在缺源现场实测。原9f82c24d的失败日志仍保留。
