# CI 头像用例的实际渲染字节

2026-12-09，准确提交a1e3ea83的完整包已通过732文件校验，新的无桌面KVM已开机。扩展后的886项CI执行中，第3分片147通过、1失败；其余五分片、前端预检、后端、原生依赖、安装器和维护Socket通过，汇总正确保持失败。

失败为[头像用例](https://github.com/leng125172-code/whale-deck/actions/runs/48283517796/job/148232892761)：`a use-only role can manage a private avatar without dropping edits`在HTTP200后从Playwright Response.body读到空Buffer，未到后续页面图像断言。原日志已保留；未据此认定实际图片一定为空，也不宣称已确定Chromium传输的根因。

用例继续要求HTTP200、reduced-motion静帧请求、页面头像可见且naturalWidth=1。精确字节检查改为读取页面实际渲染的blob URL，拒绝其他协议，并逐字节核对原PNG；保留坏文件拒绝、旧图保持、未保存正文保持、移除头像及无传输权限时无卡片下载入口等断言。没有跳过用例、删除字节校验或放宽超时。

修正后生产构建Chrome专项通过（用例4.8秒，运行18.2秒）。新的准确CI尚待，不能用本地通过替代CI回执或当前KVM整体业务验收。

后续准确提交 `64267e1fe8fbed87d3dd4ff43698d7e5f9cbffd2` 的[CI 48289451656](https://github.com/leng125172-code/whale-deck/actions/runs/48289451656)全13项成功。实际取回六个浏览器job日志，分别150、146、148、151、152、139项通过，合计886，包含前次失败头像场景；不是仅名单收集。原a1e3ea83的CI失败不抹去。新的世界书来源功能5b8ab746另有自己的准确CI，不能套用本条旧提交的成功。
