# 登录器视觉资源

联网版与单机版均使用 `wwwroot/images/launcher-hero.jpg` 作为背景，保留等比铺满和原有渐变遮罩。

- 背景：用户指定的游戏톡文章「내 던파 캐릭터는 스킬 개화로 강해졌을까」配图，1280 × 685，JPEG；保存下载原始字节，未重新压缩。
- [背景来源](https://images.openai.com/static-rsc-4/RG29gp59IC4ylR9HfdWe7Tt4PCbvKKN3qzxMKFNY_h-bRGtnb7cDwvBglrbIB5ZmMpjGZuvpvTJ-iYUE2SptY6ZG4FGASWKTWymQDAGo7YcjgtIS9H030ChQI4GeOkDQe8iq9QoH9_fklTl7sG7oiznHJYIzaoVBmGl3X90r240?purpose=inline)。
- 图标：`Launcher/Assets/dnf.ico`，于 2026-11-11 从 `E:\Project\DNF\DNFClient-Rebuildtest\DNF.exe` 的首个图标组提取，保留全部四个图像资源。
- 联网版、单机版与引导器通过 `ApplicationIcon` 共用该 ICO；两个 WPF 窗口另以嵌入的 `Assets/dnf.ico` 设置窗口图标。

资源随源码保存，构建不依赖原始 EXE 或在线图片地址。
