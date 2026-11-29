# Supermarket Motion Comfort

《Supermarket Together》Steam Windows 版的本地画面 Mod。走动、转身或切镜头时柔和压暗画面边缘，左右两侧的参照点在固定位置淡入，停下后这两种效果逐渐消失。中心点可作为注视位置。舒适模式还会关闭 URP 动态模糊，并抑制玩家镜头的 Cinemachine 噪声晃动（存在时）。

## 安装和更新

退出游戏，下载并双击 [SupermarketMotionComfort-Setup.exe](https://github.com/SunRichardSKT/SupermarketMotionComfort/releases/latest/download/SupermarketMotionComfort-Setup.exe)。安装器会查找 Steam 游戏目录，下载最新 Mod 并校验文件。首次安装会补齐 BepInEx 5。以后每次打开同一个 EXE，都会检查 GitHub 最新版本并按需更新。连不上 GitHub 时，可用「离线安装」安装内置版本。

## 游戏内快捷键

| 快捷键 | 功能 |
| --- | --- |
| F8 | 开关舒适模式 |
| Shift + F8 | 循环边缘遮罩强度（关、轻、中、强） |
| Ctrl + F8 | 开关中心点 |
| Alt + F8 | 开关左右两侧的参照点 |
| F7 | 开关游戏内经营面板 |
| 按住 F6 | 指引中对准货位，用手中的箱子快速取放 |
| F9 | 导出当前店铺快照 |
| Shift + F9 | 打开最近一次成功导出的文件夹 |
| F10 | 联机访客打开统计桌后，开始或暂停读取选定日期范围 |

默认打开舒适模式、边缘参照点、中心点和中档遮罩。参照点可与遮罩一起使用，也可以用 Shift + F8 把遮罩调到「关闭」后单独使用。设置自动保存在 `BepInEx/config/local.supermarkettogether.motioncomfort.cfg`。日常视野和收银台等独立镜头的视野仍由游戏设置控制。打开菜单和切到其他窗口时会隐藏中心点。

已安装 [BepInEx 5（Windows x64）](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2) 的电脑，可以把 ZIP 解压到游戏目录，合并其中的 `BepInEx` 文件夹。安装或移除 Mod 前先退出游戏。卸载时移除 `BepInEx/plugins/SupermarketMotionComfort.dll`。

## 调价枪快速定价

拿着调价枪对准货架上的普通商品时，「你的价格」会预填为枪上显示的市场价 × 2 − $0.01。例如市场价 $4.50 会预填 $8.99。可以继续用原来的滚轮或小键盘编辑，按游戏原有的改价键提交。

此功能默认打开。要恢复原来的预填方式，可以在 Mod 配置中将 `[Pricing]` 下的 `PriceGunDoubleMinusCent` 改为 `false`。

## 游戏内经营面板

进店按 **F7** 打开。面板提供经营总览、定价、补货采购、3/7 天销售趋势、员工与动线、扩张技能和货架整理。访客收到的「嫌贵」和「找不到」反馈按商品记录。

在游戏的中央定价机里按 F7 可提交价格。访客需要房间管理权限，批量应用需要原生定价机升级。提交和撤销均逐项检查现价并等待游戏回传。采购草稿供复制和核对，使用游戏的订货界面购买。

### 货架整理

在 **F7 → 货架整理** 点「生成全店方案」。它会用商品分类、名称、品牌和现有摆放判断相似性，优先合并同款，给出货架类型、容量允许的移动方案。默认保留没有库存的现有标签。可以按商品名称、商品编号或货架编号筛选，直接选中一项安排，也可以从第一项开始。

点「开始指引」或「安排这项」回到店里。拿一个普通空箱，对准橙色取货位，按住 **F6** 取货。走到绿色货位后按住同一键上架。快捷键调用原版取放动作，等待库存回传再继续。松开即可停止后续动作，也可以继续用游戏原按键。完成一项后指引会进入下一项。

联机访客可以查看方案与现场指引。有原版补货权限且货位在原版交互距离内时，可以用快捷键搬货。队友改动了计划里的相关货位时，可以用最新库存重新规划。快捷键可在配置的 `[Reports]` 下用 `ShelfTransferKey` 修改。

## 店铺快照

进店后按 **F9**，导出到游戏目录下的 `BepInEx/SupermarketMotionComfortReports`。按 **Shift + F9** 打开最新报告。将 `store-snapshot.json` 和 `AI-Guide.md` 交给 AI；要讨论动线时，可打开 `店铺布局.html` 查看设备分布并截图。导出只读取游戏内存，文件保存在本机。

报告包含当前资金与加盟等级、技能和商品解锁、员工槽位与岗位技能、库存与价格、账单与订单，以及货架、收银台和设施的位置。房主或单人报告还包含当天经营统计和部分实时状态。地图是设备坐标示意，墙体和通道宽度不在报告范围内。

### 访客查看逐商品历史

进店后打开游戏里的统计桌，选择已结束营业日和日期范围，按 **F10**。进度会保留在本次联机会话中，保持统计桌打开即可继续读取。商品多时需要数分钟，可以按 F10 暂停，之后按同键继续；按 F9 也可以随时导出已收到的记录。换日期范围后再按 F10 可补充其他营业日。

逐商品销量、销售额、进货量与进货成本写入 `product-sales-history.csv`，只包含统计桌原生界面允许查询的商品和已返回的日汇总。访客看到的装袋、营业日报、促销、排队商品、员工与玩家手持库存、订单商品及生产库存也会按各自来源纳入快照。装袋事件另见 `checkout-observations.csv`，作用是参考当日动销，实际付款和加入前的当日流水由房主掌握。

## 构建

使用 PowerShell、.NET SDK 和本机游戏文件。把官方 BepInEx 5.4.23.2 Windows x64 ZIP 解压到单独的文件夹，并将路径传给构建脚本。

```powershell
.\build-release.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Supermarket Together' -BepInExDir 'D:\Tools\BepInEx'
```

发布新版时在 `VersionInfo.cs` 修改版本号。把 `dist` 中带版本号的 EXE 以 `SupermarketMotionComfort-Setup.exe` 的名称上传，再上传 Mod ZIP 和 `update.json` 到对应的 `v版本号` GitHub Release。安装器从最新公开 Release 查找更新。
