# assets

运行时大资源不在本仓库 git 中，避免仓库膨胀。请从 Releases 的 `癫疯之作.zip`（0.13.92）中取以下文件放到这里：

- `assets.pack`
- `ground_albedo.png`
- `ground_normal.png`
- `tunnel_minimap.png`

发布 zip 里它们在 `BepInEx/plugins/SP2AC5Tunnel/resources/` 下；解压后复制到这层即可。这样 `build.ps1` 才能通过资源存在检查并编译 DLL。运行 mod 不需要本仓库的 `assets/` 目录，直接使用发布 zip 即可。
