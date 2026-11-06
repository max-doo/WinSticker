# WinSticker 本地文件搜索技术设计

2026 年 11 月 6 日 · 选型与开发方案

## 选型结论

官网版采用随 WinSticker 离线分发的 Rust 索引服务。以 `find-my-files` 的 `05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9` 为初始基线，复用其 NTFS 扫描、USN 增量更新、索引快照和管道协议。在此基础上实现按页合并、Everything 1.4 查询语义和服务端结果可见性控制。WinSticker 主进程保持普通权限，继续在现有弹窗中混排文件、应用和 WinSticker 内容。 [find-my-files 源码与许可证](https://github.com/P4suta/find-my-files/tree/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9) · [WinSticker 搜索编排](../../src/WinSticker/Services/SearchEngineService.cs)

首版的对齐范围是本机固定 NTFS 卷上的文件名、文件夹名、路径与常用文件属性查询，包括逐键响应、连续分页、实时变更和重启补追。文件内容与全文索引，以及 ReFS、可移动卷和 SMB 共享的覆盖，分别评估。Store 版与选择按用户安装的官网版使用同一界面和普通权限的文件搜索入口，结果范围以可用的用户搜索源为准。 [Everything 搜索行为](https://www.voidtools.com/support/everything/searching/) · [Windows Search 索引范围](https://learn.microsoft.com/en-us/windows/win32/search/-search-indexing-process-overview)

## 为什么采用这个方案

当前的 Everything SDK 负责进程间通信，文件索引来自另一个正在运行的 Everything 实例。WinSticker 自己已经处理了搜索热键、结果分页、应用内内容混排和打开文件等操作，所以改造范围可以集中在文件提供器。独立服务把需要提权的卷访问放到单独的进程中。它用 MFT 批量建立初始索引，用 USN 日志追踪增删改名，再用按卷快照保留已完成的工作。这个边界也让索引服务可以在空闲时退出，回收自己的内存。 [Everything SDK](https://www.voidtools.com/support/everything/sdk/) · [Microsoft USN 权限说明](https://learn.microsoft.com/en-us/windows/win32/fileio/using-the-change-journal-identifier) · [上游快照设计](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/docs/adr/0010-snapshot-raw-pod-no-compat.md)

WinSticker 前身曾把 USN 卷访问放在应用进程内。普通权限启动时会退回目录扫描，扫描索引的上限为 30 万条。恢复这套实现仍需解决提权和数百万条全盘覆盖。独立服务保留普通权限的桌面交互，也把全盘索引的资源开销与应用分开。 [历史替换提交](https://github.com/Tianyu199509/DeskBox/commit/82cd480f8cc4859e20cd39cf4234f0996ac9c4da) · [历史索引基准](stage-reports/rust-stage-6c-search-core-report.md)

| 方案 | 取舍依据 |
| --- | --- |
| **find-my-files** | 已有原生服务、紧凑快照、日志重放、查询取消和分页协议。D 盘重启验证了快照恢复和停机变更补追。原版的宽查询有一个可定位的多卷合并瓶颈，按页合并原型已验证同序输出。选作开发基线。 [源码](https://github.com/P4suta/find-my-files/tree/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/engine) |
| **goz** | 热查询快，原型已验证三盘实时更新。但固定版本每次启动都冷建索引，三盘约 448 万条需约 30 秒才能全部就绪。若采用它，需要自行维护持久化快照和 USN 恢复，再补齐布尔与正则语法。 [恢复源码](https://github.com/mustafaahci/goz/blob/5d4342758465b66ec0378797f3fb3d8741c600c7/crates/goz-core/src/usn/cursor.rs) |
| **Lertaro** | 已有快照、后台服务和更广的盘型覆盖，空闲内存较低。D 盘约 201 万条时，冷建约 6.5 秒，重启约 0.51 秒报告就绪，随后仍花约 3.9 秒才让停机期间删除的文件从结果中消失。热恢复后宽查询 `e` 的 P95 约 189 毫秒。适合在扩展盘型覆盖时参考。 [恢复源码](https://github.com/Lertaro/Lertaro/blob/006f854f91d2f8639783b3e1841f573f7e044747/Core/DriveMonitoring/DriveRecovery.cs) |
| **Windows Search** | 普通权限即可查询系统已有索引，适合作为用户范围的搜索来源。覆盖取决于 Windows 的索引设置和当前账户的访问范围。 [索引过程](https://learn.microsoft.com/en-us/windows/win32/search/-search-indexing-process-overview) |

### 验证数据与边界

测试使用同一台 x64 Windows 机器上的现有 NTFS 卷。管道测量由普通权限的 C# 探针发起。每组重复查询预热 3 次，记录后 20 次，首屏最多 200 条。下表将原版服务的管道耗时与单独的引擎内原型分开记录。

| 实验 | 观察结果 |
| --- | --- |
| D 盘建索引与恢复 | 约 201 万条记录，冷建约 3.7 秒，快照恢复约 0.33 秒。首轮查询正确反映服务停机期间的新增、改名与删除。 |
| 实时更新与分页 | 205 个带中文名的测试文件可分页返回 200 条和 5 条，共 205 条唯一结果。冷启动试验中，单文件新增约 291 毫秒可见。 |
| 原版三盘管道首屏 | C、D、E 共约 448 万条记录。`kernel32.dll`、`.pdf`、`e` 的 P95 分别约 0.52、4.1、669 毫秒。`e` 匹配近 300 万条，原版在返回查询句柄前就完成了全量跨卷合并。 |
| 同一批三盘快照上的按页合并 | 对 `e` 按名称排序，全量合并约 388 毫秒，合并前 200 条约 0.04 毫秒。按名称、大小、修改时间排序时，偏移 0、200、10,000 的结果与原合并算法逐条一致。21 个不同输入的扫描与首屏合并 P95 约 52 毫秒。 |
| 资源占用 | x64 服务 EXE 约 4.4 MiB，检查到的静态导入均为 Windows 系统库。三盘快照约 243 MiB，原版服务在宽查询后约 295 MiB 工作集、513 MiB 私有内存。空闲退出和重启恢复已验证。 |

按页合并原型运行在已加载的快照上，52 毫秒包含引擎扫描和首屏合并，WinSticker 端到端性能要等正式接入后测量。0.04 毫秒仅对应合并步骤。排序一致性是相对上游原合并算法，Everything 的同名排序与查询语义仍要单独对照。上游恢复与协议测试共通过 32 项。x64 服务已构建和实跑，ARM64 已通过编译检查，原生链接、打包和实机验收属于后续工作。

## 实现约定

```mermaid
flowchart LR
    Popup["WinSticker 搜索弹窗"] --> Engine["搜索编排与结果混排"]
    Engine --> Provider["文件搜索提供器"]
    Provider -->|官网版全盘搜索| Pipe["本机版本化命名管道"]
    Pipe --> Service["Rust 索引服务"]
    Service --> Volumes["NTFS 卷与 USN 日志"]
    Service --> Snapshots["按卷快照与重放位置"]
    Provider -->|普通权限搜索| UserSearch["Windows Search 用户可见范围"]
```

### 查询与分页

由文件提供器管理管道连接、查询句柄和服务状态。现有 [搜索编排](../../src/WinSticker/Services/SearchEngineService.cs) 负责结果混排，[弹窗视图模型](../../src/WinSticker/ViewModels/SearchPopupViewModel.cs) 继续负责输入取消、增量显示和加载更多。先接默认按名称排序的路径，现有结果排名和文件操作在 WinSticker 一侧继续处理。

- 服务保留每个卷的有序匹配和当前合并位置。收到页请求时再推进跨卷合并，按排序键与固定的平局规则输出结果。同一查询、同一排序与同一索引版本下，顺序分页结果必须连续。
- 保留上游每帧最多 64 条的协议上限。WinSticker 用同一个结果句柄依次取 64、64、64、8 条形成 200 条界面页。查询变化、连接中断或弹窗关闭时，取消过期工作并释放结果句柄。卷重建导致句柄失效时，重新发起查询，并重置分页位置。 [上游协议上限](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/engine/crates/fmf-contract/src/limits.rs)
- 普通模式直接构造大小写不敏感的字面匹配条件，保留当前整段短语行为。高级模式对照当前 Everything 1.4 的解析结果，先覆盖引号、AND、`|`、`!`、`<…>`、驱动器和目录范围、`ext:`、`file:`、`folder:`、`size:`、`dm:` 与常用 `regex:`。重点补齐布尔优先级、分组、相对日期和修饰符，区分不支持的语法与合法的零结果。大小、时间的首次排序分别测量，避免把派生排序的开销混进默认名称搜索。 [现有查询封装](../../src/WinSticker/Services/EverythingSearchService.cs) · [上游解析器](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/engine/crates/fmf-core/src/query/ast.rs) · [Everything 搜索语法](https://www.voidtools.com/support/everything/searching/)

### 索引状态与服务寿命

按卷保存索引、卷标识、日志标识与已应用到索引的 USN 位置，快照与位置一并原子提交。服务启动时校验快照和日志可重放范围，并记录这次恢复必须追到的位置。对该卷完成补追后才报告就绪。快照损坏、卷身份变化、日志重建或旧记录被回收时，只重建受影响的卷。其他卷可以继续提供结果，界面需显示当前结果范围仍在更新。上游原实现先发布 `Ready` 再开始追日志，实测首轮正确仍不足以作为状态保证。 [上游恢复流程](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/engine/crates/fmf-core/src/engine/worker.rs)

首次使用文件搜索时按需启动服务，索引预热与弹窗显示并行。服务启动、补追或重建时，弹窗先显示已有应用内结果和文件索引状态。弹窗关闭时释放搜索连接，给短时间内重开留出宽限期。无活跃客户端后保存快照并退出。宽查询优先减少完整跨卷结果数组的分配，按首屏、持续查询、空闲退出前后分别记录服务和 WinSticker 的内存。上游 Rust 工具链要求 1.97，WinSticker 当前原生模块固定在 1.96。先用独立的索引服务构建入口固定版本，现有 Rust 产物的工具链升级单独验证。 [上游构建配置](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/engine/Cargo.toml) · [WinSticker Rust 工具链](../../rust-toolchain.toml)

### 权限与发行

官网版由管理员安装模式管理服务。服务二进制、配置和快照放在标准账户不能篡改的位置。管道只接受本机获准的 Windows 用户，并核对调用者身份。客户端核对管道服务进程与 SCM 中登记的服务进程一致。服务命令限制在搜索、索引状态和分页所需范围内。

连接授权与文件可见性分别执行。生产服务以调用者的 Windows 令牌校验其能否列出结果所在目录，以及能否访问要返回的文件元数据。原始索引的总数、存在性和被拒绝的路径也属于权限边界。弹窗分页以可见结果和是否还有可见结果为依据。若首屏需要跳过不可见条目，由服务继续推进合并游标，在权限校验后再发出结果。多账户、显式拒绝 ACL、权限变化和管道冒充是正式发布前的必测场景。首屏延迟验收使用启用了权限校验的服务。 [上游权限模型与剩余风险](https://github.com/P4suta/find-my-files/blob/05ce0eaf073ec6b0f024438ec7ea112f5e5d50d9/docs/SECURITY.md) · [Windows 文件访问权限](https://learn.microsoft.com/en-us/windows/win32/fileio/file-security-and-access-rights)

官网安装包按 x64、ARM64 分别携带匹配的原生服务和许可文件，安装、升级和卸载走现有离线发布链。覆盖升级先处理运行中的服务，再替换载荷。快照格式不兼容时由新版本逐卷重建。Store MSIX 的高权限服务涉及受限能力，首版按普通权限接入 Windows Search，并显示可用索引范围和不可用状态。 [WinSticker 离线发布脚本](../../scripts/publish-aot-retail.ps1) · [现有安装配置](../../installer/WinSticker.iss) · [Microsoft 打包服务能力](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/app-capability-declarations)

## 开发顺序与验收

| 阶段 | 交付与通过条件 |
| --- | --- |
| **1. 后端性能与正确性** | 在固定上游版本上实现按页合并和恢复就绪状态。用小型可复现语料验证同序分页、取消、卷重建与句柄失效。用约 450 万条多卷样本复测新旧服务的首屏耗时和内存，特别覆盖单字符、宽泛匹配与连续输入。 |
| **2. WinSticker 搜索接入** | 通过现有弹窗验证从最后一次键入到 200 条首屏显示的 P95 不超过 100 毫秒，使用热索引和混合输入，包含管道、解码与渲染。验证连续翻页无重无漏、旧查询结果不覆盖新查询、文件变更通常在 1 秒内可见。 |
| **3. 查询行为与恢复验收** | 使用同一语料、卷范围、隐含过滤和排序设置与 Everything 1.4 对照。比较结果集合和分页顺序，单独记录同名、中文、长路径、硬链接、目录移动和大小时间边界。验证服务停机变更、日志回卷、快照损坏、卷脱离和重接。约 200 万条样本的有效快照恢复目标为 1 秒内达到可用且已追平的状态。 |
| **4. 权限与发布** | 通过多账户实机测试以及 x64、ARM64 原生构建与 Windows 实机验证。验证离线安装、升级、卸载、禁用和空闲退出。安装验收机器不安装 Everything。现有 Everything 提供器作为开发阶段的比对基准，官网版通过替换验收后移除运行时依赖。 |

性能记录包含卷范围与条目数、测试输入、冷建及重启耗时、首屏 P50/P95、文件变更可见延迟、服务与主进程的工作集和私有内存，以及快照大小。正式发版判断基于真实弹窗和安装包的结果。引擎内原型和单卷管道测量用于定位瓶颈与比较改动。
