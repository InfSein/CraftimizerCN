# CraftZero 制作助手

在「设置 → 制作助手 → 通用 → 算法」中选择「CraftZero」。首次启用前先安装对应的 x64 动态库。默认仍使用 CraftimizerCN 原有求解器，宏编辑器和配方笔记保持原有逻辑。每次推荐一个动作，点击技能或输入 `/cccraftaction` 执行。求解在后台进行，调整「每步模拟次数」可以改变搜索预算，默认 512 次。

- 游戏中的配方、职业、同步后的配方等级和当前盘面直接由 Lumina 和 Dalamud 提供。无需 HTTP 服务或额外配方数据文件。
- 制作助手从当前宇宙任务的配方和临时技能识别奇迹之材、宇宙稳手。任务信息尚未就绪时，按配方编号在游戏任务表中查找。技能槽暂时不可用时仍显示相应选项，求解只使用实时可用的技能和次数。取消勾选会阻止求解器推荐新使用该技能，已有的增益仍计入计算。实际剩余秒数、次数和持续步数取自游戏。使用任务技能时会重新核对当前槽位。
- 收藏品目标可选自动、满品质或当前配方提供的具体档位。自动沿用配方既定目标，助手内通过单选按钮切换，档位数值按收藏价值显示。每次新制作重置为自动。
- 点击「调试曲线」打开独立窗口。横轴按观测顺序标出游戏步数，同一步内的零步技能可以产生不同盘面。纵轴显示进展与品质相对各自上限的百分比，以及模型的成功概率估计。球色与两条增益色带表示做决定时的状态。悬停查看，点击锁定，选择「跟随最新」恢复自动跟踪。新制作开始时清空上一份记录。
- 「稳手」下方的橙红色 MPC 色带标出求解器返回 `mpc_handoff` 的回合。悬停或锁定这些回合时，推荐动作旁会显示「MPC 接管」。MPC 可以和奇迹之材、宇宙稳手同时标出。
- 点击「调试 · 输出头 / Top K」查看当前选中回合的网络输出、搜索值与候选，按概率降序排列。在确定性收尾或其他未返回输出头的回合，胜率曲线留空。胜率是模型估计，不保证实际成功。

## 模型管理

选择 CraftZero 后，算法设置下方会显示本地模型及来源。进入设置页只读取本地文件。

- 「检查模型更新」会获取签名清单，对比本地权重，并显示版本、文件大小及是否需要更新。这个按钮不会下载模型。
- 「下载模型」或「下载最新模型」会立即获取并验证权重，显示当前来源与下载进度。即使已是最新也可以重新下载。当前制作保持原来的模型。
- 「打开模型目录」可查看已验证的缓存。随安装包附带的权重位于插件目录中。

## 本地构建

使用 .NET 10、Dalamud API 15 和 Rust。仓库根目录的 `CraftZero` 子模块固定了兼容 ABI v1 的[原生推理源码](https://github.com/Loskh/CraftZero)。在 Windows x64 的仓库根目录执行以下命令。切换插件分支或拉取更新后，重新运行第一条命令即可同步到该版本指定的源码。

```powershell
git submodule update --init --recursive -- CraftZero
$cz = (Resolve-Path .\CraftZero).Path
cargo build --release --locked -p craftzero-inference --manifest-path "$cz\inference\Cargo.toml"
dotnet build CraftimizerCN/CraftimizerCN.csproj -c Release -p:Platform=x64 `
  -p:CraftZeroNative="$cz\inference\target\release\craftzero_inference.dll" `
  -p:CraftZeroWeights="D:\Models\exit44_soup.safetensors"
```

子模块不含模型权重。若要打包离线权重，请将 `CraftZeroWeights` 改为本机文件路径。使用在线下载时可省略该参数，并去掉上一行末尾的反引号。

在 `CraftimizerCN/bin/x64/Release/CraftimizerCN/latest.zip` 中核对插件和原生 DLL。解压到单独目录，将里面的 CraftimizerCN.dll 加入 Dalamud 开发插件，避免同时启用原版。普通构建可省略两个属性，再手动放置 DLL 和可选的离线权重。替换 DLL 之后重启游戏。

权重来自 [Loskh/CraftZero](https://huggingface.co/Loskh/CraftZero)，本地推理不上传盘面。启用后匿名检查 Hugging Face 的签名清单，下载失败或校验失败时使用 hf-mirror.com。已验证的权重缓存于 `%LOCALAPPDATA%\CraftZero\models`，自动更新成功后 12 小时内复用，手动检查与下载不受此限制。离线时保留现有引擎或随包权重。新模型在下一次制作时切换。未提供任何本地权重时需要首次联网。

## 验证

```powershell
dotnet test Test/CraftimizerCN.Test.csproj -c Release -p:Platform=x64 --filter FullyQualifiedName~CraftZeroTests
```

模型下载集成测试使用环境变量 `CRAFTZERO_TEST_WEIGHTS` 指向 v44 权重，在本地模拟主站和镜像。原生测试需另设 `CRAFTZERO_NATIVE_TEST=1`，将原生库放入测试输出目录，并提供本地模型缓存或随包权重。默认跳过该项。游戏内请用普通配方、带多个收藏档位的配方、含任务技能的宇宙配方分别验证。重点检查操作后下一步建议是否更新、零步动作保留、增益到期和切换后端时是否清除旧建议。

## 来源

CraftimizerCN 原有代码的 MIT 许可见仓库 LICENSE。`Solver/Live/CraftimizerAdapter.cs` 将国服模拟器的盘面和任务技能转换为 CraftZero 请求。它和 Solver/Live/Sdk 的绑定、下载器改编自 CraftZero e9d3174 的 inference/bindings，针对 .NET 10 使用 UTF-8 JSON ABI 和编译时生成的正则表达式。CraftZero 许可见 CraftZero-LICENSE.txt。随包的 Loskh/CraftZero exit44_soup 权重未经修改，采用 CC BY-NC-SA 4.0，见 CraftZero-MODEL-LICENSE.txt。
