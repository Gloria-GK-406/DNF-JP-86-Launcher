# 登录器工作约定

- 中文沟通，新增文档放Document/。
- 本仓维护Windows WPF登录器、其测试及历史PvfProxy工具。
- 通过HTTP与服务器认证API交互，不引用服务器或patch程序集/源码。
- 服务器认证、密码持久化和票据兑换在DNF-JP-86-Server。
- 构建测试入口见README.md；不提交密码、票据、Launcher.ini或用户preferences.json。
- 目前仍独立于ClientHack，未来合并不在此次拆分范围。
