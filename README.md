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
| F9 | 导出当前店铺快照 |
| Shift + F9 | 打开最近一次成功导出的文件夹 |

默认打开舒适模式、边缘参照点、中心点和中档遮罩。参照点可与遮罩一起使用，也可以用 Shift + F8 把遮罩调到「关闭」后单独使用。设置自动保存在 `BepInEx/config/local.supermarkettogether.motioncomfort.cfg`。日常视野和收银台等独立镜头的视野仍由游戏设置控制。打开菜单和切到其他窗口时会隐藏中心点。

已安装 [BepInEx 5（Windows x64）](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.2) 的电脑，可以把 ZIP 解压到游戏目录，合并其中的 `BepInEx` 文件夹。安装或移除 Mod 前先退出游戏。卸载时移除 `BepInEx/plugins/SupermarketMotionComfort.dll`。

## 店铺快照

进店后按 **F9**，导出到游戏目录下的 `BepInEx/SupermarketMotionComfortReports`。按 **Shift + F9** 打开最新报告。将 `store-snapshot.json` 和 `AI-Guide.md` 交给 AI；要讨论动线时，可打开 `店铺布局.html` 查看设备分布并截图。导出只读取游戏内存，文件保存在本机。

报告包含当前资金与加盟等级、技能和商品解锁、员工槽位与岗位技能、库存与价格、账单与订单，以及货架、收银台和设施的位置。房主或单人报告还包含当天经营统计和部分实时状态。地图是设备坐标示意，墙体和通道宽度不在报告范围内。
