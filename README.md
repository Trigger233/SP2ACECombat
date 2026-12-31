# Null的服务器资源包-皇牌空战 / SP2ACECombat

SimplePlanes 2 的 AC5 M27a「癫疯之作」隧道竞技场 mod：把 ACE COMBAT 5 的 M27a 要塞隧道、城市、白鸟 BOSS 和原版竞速活动搬进 SP2，并附带 AC5 风格 HUD、小地图和幽灵机。

当前开发源码：**0.13.108 / Revision 255**（含 H5 墙面法线与自动灯位体积光试验）

最新发布包：**0.13.92 / Revision 253**（见 Releases；0.13.108 尚未打包）

下载：[GitHub Releases](https://github.com/Trigger233/SP2ACECombat/releases)

## 下载与安装

到 Releases 下载单包 `癫疯之作.zip`（最新发布版 0.13.92，约 85.9 MB），**整个压缩包解压到 SimplePlanes 2 游戏根目录**（和 `SimplePlanes 2.exe` 同一层）覆盖旧版即可。

- 需要 BepInEx 5（64 位 Mono）。
- 游戏版本基线：SimplePlanes 2 0.7.11.104。
- 0.13.26 起开发时把 DLL 和 resources 拆开，但发布仍然只提供一个完整 zip；DLL 约 590 KB，贴图/模型/小地图/音乐在 `resources/`。
- 压缩包不包含 `params.local.cfg`（本机 Gravy 覆盖设置）；删除它会恢复 `params.cfg` 的默认参数。
- 多人模式要求所有人使用同一个版本。当前发布包是 0.13.92；仓库源码开发版是 0.13.108（尚未打包）。同时装了 SP2SandboxAdmin 的，请使用 1.9.778 或更新。
- 旧版 SP2SoundReplace（1.6.0 或更早）请升级到 1.6.1+，避免隧道里同时播放两份音乐。

详细的装法、主要更新和配置说明见 [安装说明.txt](安装说明.txt)（0.13.92 发布版文档）。0.13.93 之后的开发改动见下方“开发源码中的改动”。

## 操作

- 用游戏原本的切换视角键选择 **AC5 HUD View**（第一人称机头视角）。
- 在 AC5 HUD View 里左键拖动转头；滚轮只缩窄 FOV，不能超过初始 Fov。
- 其他相机（Orbit、Chase、Fly-By 等）继续使用游戏原生操作。
- 切换机炮/导弹时底部会显示 `WEAPON:<名字>`。
- 干扰弹使用游戏原本的按键。

## 主要功能

### AC5 HUD View

作为真正的 `CameraController` 加入游戏相机列表，用游戏切换视角键切换。包含：

- 俯仰梯、航向带、SPEED / ALT 标尺、速度矢量
- 中央 W 机头标（显示 W 时隐藏游戏原生机枪中心准星，导弹导引圈保留）
- 动态武器栏：GUN、按真实名字列出的其他武器、DMG、FLR
- SPEED 右侧从下往上的油门线，加力时显示带框 `A/B`
- HUD 字体为游戏自带的 Military（Jefferies）；切换武器时底部显示 `WEAPON:<名字>`
- 被锁定/来袭时全部自制 HUD 变红

武器栏细节：GUN 只统计当前选中的炮，不把机枪和其他炮加在一起；其他武器按名字合并后始终显示；只有当前选中的武器行画框；DMG 包含结构损失和存活部件血量；FLR 显示剩余可释放次数，不把多个发射器的弹药相加。

### 小地图

只在隧道内（飞机或步行）显示，左下角，进/出 0.45 秒淡入淡出。

- GPU/UGUI 绘制真实隧道平面图，玩家朝向始终朝上；右侧是全隧道预览条
- 白色纸飞机：敌机、所有玩家飞机和自己
- 白色方点：地面 AA / SAM
- 短白线：所有敌方导弹
- 当前选中目标缓慢闪烁
- 自动缩放：以玩家和选中目标的中点为视图中心，目标在身后也会保证两者都在视野里；没有选中目标时回到默认前方 2.5 km / 后方 0.6 km
- 被锁定变红（和原生 WARNING / LOCKED 状态一致）

### 幽灵机

绿色 AC7 F-22A，纯视觉，无碰撞、无脚本，不影响飞行/物理/联网。

- `[Ghost] Mode=1`：幽灵永远在玩家前方 100 米（沿最快记录路径）
- `[Ghost] Mode=2`：按真实时间回放最快完成记录（默认）
- 每次进入隧道都会重新加载、重置并淡入；离开或回放结束淡出
- 自动记录本地飞机在隧道内的位置/姿态（默认 50 Hz，固定物理帧采样，`<插件目录>\tracks\*.csv`），只从**同方向、完整**的记录里选耗时最短的
- 轨迹做平滑和渲染帧外推；翼尖带两条本地空间的淡出涡流线
- 当前仓库生成时的最快完整记录：南向 163.25 秒（`track_20261231_003556.csv`）
- 配置见 `[Ghost]`：`Mode`、`LeadMeters`（默认 100）、`FadeSeconds`、`Opacity`、`VortexLines`、`VortexSeconds`、`VortexWidth`

### 竞技场、敌人和活动

- AC5 M27a 隧道竞技场：双车道镜像隧道、长直道合并大厅和北面城市
- 8 个地面炮位（SAM / AA 炮随机）；12 架 AC7 F-22A 敌机
- 敌方单位主机权威；白鸟 BOSS 由主机生成，现只做本体和击落动画
- 原版竞速活动 `AC5 隧道竞速`、原版传送点、自动门、隧道音乐、击杀减时、后追补偿等
- 竞技场内非第一人称相机（Orbit/Chase/Fly-By 等）有统一的地形碰撞兜底，避免穿墙/穿地

### 静态反射与环境

- 隧道内机体光照偏黄（方向光 + 环境光，不是全屏滤镜）
- 低画质 Static 反射：隧道内换用静态环境 cubemap；按宽厅 / 普通通道 / 长直道三套自动切换，跨区平滑过渡
- 竞技场独立雾/云处理，远离竞技场后恢复原版天气

### 开发源码中的改动（0.13.93–0.13.108，尚未打包）

- **mode 0 自动门（0.13.93）**：关门/解除距离按最近的、速度大于 60 m/s 的快机沿隧道方向的速度动态计算（`enter = min(120, 0.5v)`、`exit = min(200, max(enter + 15, 0.8v))`），200 m 内有两架及以上飞机（含慢速螺旋桨）时保持打开；mode 1 不变。
- **H5 墙面法线试验（0.13.101–0.13.103）**：只对 H5 宽厅的 52 个竖直墙面三角形使用 URP/Lit 和运行时法线贴图；原预烘焙贴图保留为自发光底图以维持原色/亮度，灯只在 H5 ±1500 m 启用。全隧道地面法线试验已关闭，其他墙面保持原样用于对比。
- **自动灯位体积光原型（0.13.106–0.13.108）**：从 `tex005` 的亮斑经 H5 内墙 UV 反推 16 个壁灯位置；0.13.108 已关闭硬边锥体网格，改为每盏灯沿 60 m 光束叠 9 层径向渐变 billboard 光晕（透明度 0.09、尺寸 6→30 m）形成柔边散射。旧的 3 个手动天花板光柱已关闭；仅 H5，其他隧道段不变。
- 这些改动集中在 `[NormalTest]`、`[WallNormalTest]`、`[VolumetricTest]`、`[LampVolumetricTest]` 参数分组，可用开关关闭；`params.local.cfg` 不随包发布。

## 配置

- BepInEx 配置：`BepInEx\config\local.sp2.ac5tunnel.cfg`（Gravy 中也可改）
- 默认参数：`BepInEx\plugins\SP2AC5Tunnel\resources\params.cfg`
- 本机覆盖：`resources\params.local.cfg`（Gravy 修改后生成，不随包发布）

主要分组：`[HudView]`、`[Ghost]`、`[Environment]`、`[Units]`、`[Boss]`、`[Catchup]`、`[Race]`、`[Minimap]`，以及开发版的 `[NormalTest]`、`[WallNormalTest]`、`[VolumetricTest]`、`[LampVolumetricTest]`。完整发布说明见 [安装说明.txt](安装说明.txt)。

## 构建

需要 Windows、.NET Framework 4.0 的 `csc.exe`、SimplePlanes 2 + BepInEx 5，以及 BepInEx 的 `BepInEx.dll`、`0Harmony.dll`。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -NoDeploy
```

默认游戏目录是 `C:\SteamGames\Steam\steamapps\common\SimplePlanes 2`，可用 `-GameDir` 指定。输出在 `dist\SP2AC5Tunnel.dll`；`-NoDeploy` 只编译不复制。构建只重新编译 DLL，不会自动把 `assets`/`resources` 复制进游戏插件目录。

源码使用 C# 5 语法（`csc` 系统编译器）；新增代码时不要使用 C# 6+ 语法。

`tools/` 下是资源/地图生成脚本，其中部分脚本需要从 ACE COMBAT 5 / AC7 提取的原始数据；这些原始提取物没有完整包含在仓库里。

本仓库只提交源码、构建脚本、默认参数与文档。为保持仓库轻量，运行时大资源 **不放在 git 中**，而是放在 Releases 的 0.13.92 单包 zip 里：`assets/assets.pack`、`assets/ground_albedo.png`、`assets/ground_normal.png`、`assets/tunnel_minimap.png` 和 `resources/music/*.ogg`。如果要从源码重新构建 DLL，请先从发布包把 `resources/` 里的 assets.pack、ground_*.png、tunnel_minimap.png 复制到本仓库的 `assets/` 目录，然后运行 `build.ps1`。`resources/params.cfg` 已包含在仓库中。

## 仓库结构

```text
src/            BepInEx 插件源码
assets/         运行时资源（assets.pack、地面贴图、小地图）
resources/      默认参数和隧道音乐
tools/          资源/地图生成工具
build.ps1       DLL 构建脚本
安装说明.txt    0.13.92 发布版的安装与更新说明
```

## 版权与声明

本项目是非官方的 SimplePlanes 2 玩家 mod，与 Jundroo、Project Aces、Bandai Namco 没有关联。代码依 [LICENSE](LICENSE) 中的 MIT 许可发布；AC5 / AC7 / SimplePlanes 2 的模型、贴图、音乐等素材版权归原权利人所有，仅作为非商业玩家 mod 的组成部分使用。若你是相关权利人并希望移除某项素材，请提 Issue。
