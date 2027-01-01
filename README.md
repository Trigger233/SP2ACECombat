# 皇牌空战·隧道风暴 / Ace Combat: Tunnel Storm

**把《皇牌空战5》M27a 的隧道要塞搬进《SimplePlanes 2》的多人地图 mod。**

你开着自己的 SimplePlanes 2 飞机，从城市一侧进入一条贯穿山体的长隧道：钻过自动门、躲避防空炮和敌机，和朋友竞速或互相攻击；白鸟 BOSS 会在主机头顶现身。隧道里配有 AC5 风格的 HUD、小地图、10 首音乐和绿色幽灵机。

> **English:** Ace Combat: Tunnel Storm is a multiplayer map mod for SimplePlanes 2. It recreates Ace Combat 5's M27a tunnel fortress as a long underground arena with gates, AA guns, enemy aircraft, a boss, AC5-style HUD/minimap/music and ghost aircraft. The Ace Combat 7 aircraft included here are enemy and ghost visuals only — they are not pilotable SimplePlanes 2 craft.

## 下载

- 最新版本：**0.13.196**（Revision 255）
- 发布包：[GitHub Releases](https://github.com/Trigger233/SP2ACECombat/releases)（文件 `AceCombatTunnelStorm-0.13.196.zip`）
- 需要 **SimplePlanes 2**（开发基线 0.7.11.104）和 **BepInEx 5**
- 多人游戏时，所有玩家必须使用同一个版本

## 安装

1. 确认游戏根目录已有 BepInEx 5（能看到 `BepInEx` 文件夹）。
2. 把发布包**整个**解压到 SimplePlanes 2 根目录（和 `SimplePlanes 2.exe` 同一层），提示覆盖时选“是”。
3. 需要覆盖的不只是 DLL：`resources\` 里有地形、模型、幽灵机、音乐和音效。
4. 本机的 `params.local.cfg` 不会随包发布，留在原处即可；删掉它会恢复默认参数。
5. 音效替换已内置，由 `[SoundReplace] Enabled` 控制，默认开启。如果还装着旧的独立 SP2SoundReplace，建议移除，避免重复替换。

压缩包内还附带 `安装说明.txt`，包含更详细的配置与多人说明。

## 能玩什么

### 隧道、城市与竞速

- AC5 M27a 要塞隧道竞技场：双车道镜像隧道、长直道合并大厅、北侧城市、自动门和高低杠门。
- 原版竞速活动 **AC5 隧道竞速**：64 个检查点、13 个错开的出生点，从城市侧（北口）出发；使用游戏原版的计时、排名、检查点重生和结算。1 星 ≤6:30、2 星 ≤4:30、3 星 ≤4:00。
- 竞速可选「道具赛模式」：开启后启用后追补偿，后车减阻、领跑者加阻，把差距往 800 m 拉；目前不会额外发道具，武器仍用你自己的。
- 开局先全员友方，过第一个分叉口后开放 PvP；先完赛的玩家出现后约 90 秒结束比赛。
- 真人击杀真人可减少完赛时间：按击杀时比赛分钟数增加，每场最多减少 60 秒。

### 敌人与白鸟 BOSS

- 8 个地面炮位，随机生成 AC7 的 AA 炮（gepa「猎豹」）或 SAM 车（avng「复仇者」），30 秒重生。
- 12 架敌机：F-22A / F-16C / Su-37 各 4 架，15 秒重生、200 m/s 环飞。
- 敌方单位完全由主机模拟；其他玩家只显示并由主机同步伤害、击毁、重生和名字。
- 敌方导弹速度 250 m/s、寿命 30 秒、最小发射距离 200 m，只碰炸；当前制导为比例导引，系数 0.3，最大转向 15°/秒。干扰弹会使导弹脱锁。
- 白鸟（Arkbird）由主机在 Gravy 菜单生成，固定在主机上空 5000 ft，200 m/s 巡航；当前只做了本体、血条和击落动画，约 12 秒俯冲坠地后产生一次大爆炸，不会攻击。

### 屏幕、HUD 与相机

- **AC5 HUD View**：第一人称机头视角，包含俯仰梯、航向带、SPEED/ALT、速度矢量、W 机头标、油门线、A/B、武器栏、DMG 和 FLR 等 AC5 风格 HUD。
- **AC5 Chase View**：第三人称追尾视角，机后上方跟随、随滚转、速度拉远、加速度镜头偏移；按住鼠标左键可环视，松开平滑回正。同样显示 AC5 HUD、武器栏、目标框和飞机图标。
- AC7 风格目标框：随距离缩放、锁定显示 X、选中目标慢闪、所有目标显示名字与距离；点击目标框可以切换当前目标，友军显示蓝色。
- 右下角飞机图标是玩家当前飞机的实时俯视渲染，在出生/重生时立即生成。
- `DMG` 显示：按部件受损比例从高到低取最严重的 30%（向上取整、至少 1 个）累加，可超过 100%。
- 字体为 SP2 的 Military（Jefferies）；切换武器时屏幕下方会显示 `WEAPON:<名字>`。

### 注视敌机

在游戏原版 **Settings → Controls → Craft** 里找到 **Look at Target (AC5)**，自己绑定一个按键（没有默认键位）。

- 默认是**按住**：按住时 AC5 HUD / Chase 相机会平滑转向当前选中目标，松开回正。第三人称会绕着飞机旋转，让目标保持在画面中心。
- 打开 Gravy 菜单里的 `[LookAt] Toggle`，或把 `params.cfg` 里的 `[LookAt] Toggle` 改为 `true`，就变成**按一下切换**。
- 注视时屏幕下方会显示纸飞机，指示玩家飞机机头相对当前相机的朝向。
- `[LookAt] Smooth` 可调转向速度；`ShowHeading` 控制纸飞机显示。

### 幽灵机

- 覆盖 AC7 全部 48 型可驾驶机体的幽灵机外观，包含 DLC 与 Top Gun 变体；每次进入隧道随机更换，不会连续两次相同。
- 当前多数机型的幽灵外观来自低模导出，部分会比较方块；F-22A / F-16C / Su-37 使用较精细的机身。
- 敌人仍然只用 F-22A / F-16C / Su-37；`[Ghost] AllAC7Models` 可以关闭全部机型列表，回到原来的三型。
- 幽灵机纯视觉、无碰撞、不联网；会自动录制你的隧道飞行轨迹（默认 50 Hz），并在下次从同方向、完整记录里挑最快的一条回放。当前内置参考记录为南向 163.25 秒。
- `[Ghost] Mode=1`：幽灵永远在前方 100 m；`Mode=2`（默认）：按真实时间回放最快记录。

### 小地图、音乐与音效

- 左下角小地图只在隧道内显示，使用真实隧道平面图；玩家箭头固定朝上，前方约 2.5 km。右侧是整个隧道的总览条，底部提示前方弯道。
- 小地图显示敌机、所有玩家、自己、AA/SAM、敌方导弹和选中目标；被锁定时变红，并自动缩放以包含你和目标。
- 隧道音乐共 10 首 OGG（AC5 / AC8 曲目），进入隧道随机播放、离开淡出恢复；小地图左上角显示当前曲名。
- 音效替换整合在主 mod 中（警报、机炮、爆炸、目标锁定与部分界面声），可整体关闭。

## 操作速查

- **切换视角**：用游戏原本的切换视角键选择 `AC5 HUD View` 或 `AC5 Chase View`。
- **转头/环视**：AC5 HUD View 和 Chase View 都按住鼠标左键拖动；HUD View 用滚轮缩窄 FOV。
- **注视目标**：先在 Settings → Controls → Craft 绑定 `Look at Target (AC5)`，然后在 AC5 HUD / Chase 视角里按住（或切换模式开启后保持开启）。
- **干扰弹**：游戏原本的干扰弹按键。
- **武器切换**：游戏原本的切换武器按键。

## 配置

- 默认参数：`BepInEx\plugins\SP2AC5Tunnel\resources\params.cfg`
- 本机 Gravy 覆盖：同目录 `params.local.cfg`（不随包发布，删除即恢复默认）
- Gravy / BepInEx 配置：`BepInEx\config\local.sp2.ac5tunnel.cfg`

常用分组：

```ini
[LookAt]
Enabled = true
Toggle = false      ; false=按住，true=切换
Smooth = 6.0
ShowHeading = true

[ChaseView]
Enabled = true
Distance = 18
Height = 3.5
GOffsetMeters = 1.25
GCap = 12

[Ghost]
Mode = 2
RandomModels = true
AllAC7Models = true

[HudView]
ShowTargetBox = true
ShowAircraftView = true
ShowWhiskey = true

[GunTracerFx]
Enabled = true
LocalPlayerOnly = true
TrailEnabled = true
TrailLength = 25
```

其他分组还有 `[TunnelMusic]`、`[SoundReplace]`、`[Environment]`、`[Units]`、`[Boss]`、`[Catchup]`、`[Race]`、`[Minimap]` 等。

## 已知说明

- **这不是“驾驶 AC7 飞机”的 mod**。AC7 机体只用作敌方/幽灵机外观，并不能作为 SimplePlanes 2 的载具驾驶；本 mod 里你驾驶的是自己的 SP2 飞机。
- 幽灵机目前包含全部 48 型可驾驶机体外观，但不少新导出模型是低模，细节有限。
- 白鸟 BOSS 目前只有本体、血条和击落动画，不攻击，也没有分离的机翼/武器部件。
- 0.13.16 起不再做联机版本兼容性检测，请自行确认所有玩家版本一致。
- 英希溪谷 / Karst 实验地图不在本发布包中。
- 建议保持 `SP2SoundReplace` 为集成版本；旧的独立版可能和内置音效替换重复。

## 开发与构建

源码使用 BepInEx 5 + Harmony；主要文件：

- `src\`：插件逻辑、HUD、相机、幽灵机、资源包读取
- `tools\`：资源打包脚本
- `resources\params.cfg`：默认参数
- `build.ps1`：编译到 `dist\SP2AC5Tunnel.dll`

发布包只包含 DLL、资源和安装说明；`params.local.cfg`、开发安装包备份和本地录制的幽灵轨迹不随发布包分发。

## 版权与声明

这是非官方的玩家自制 mod，与 Jundroo、Bandai Namco 无关。《皇牌空战 5》《皇牌空战 7》的模型、贴图、音乐等素材版权归原权利方所有，仅用于非商业的粉丝创作与分享。
