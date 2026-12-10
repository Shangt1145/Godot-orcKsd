# OrC-KSD 2.0.0-rc.3（2026-12-10）

RC.3 修的是**联机 DIY 效果**：过去自建词条/中文文本词条在服务端只能带上卡面、数值和规则标签，
效果不执行。现在显式 program 词条与中文文本词条都能在外部服务端、内嵌服务端真实触发。
Windows 与 Android **双端同版本发布**。

## 修复：联机词条效果不执行

- 卡包现在同时写出引擎认的 `keywords.json`：此前只写 `network-vocabulary.json`，
  服务端 `CardPackKeywordLoader` 读不到任何词条，卡面在、效果不跑。
- 引擎在 `CreateMatchAsync` 建局前注册各包的 program 词条（`ProgramKeywordComponent`），
  位置在 `KeywordRegistry.Snapshot` 冻结之前；`RegisterOrReplace` 幂等，多局重开安全。
- 桌面外部服务端启动时会收到宿主程序集路径（`--script-assemblies`，引擎 issue #6 / `7655007`），
  DIY 生成的 csx 在编译期不再报“名称 Kards 不存在”。

## 中文文本词条 → 引擎原生 program

- 结构化图里可安全映射的 op（`changeAttribute` 攻防增减、`draw`、`damage`）转成引擎原生
  `KeywordProgram`，与显式 program 共用注册链，不再依赖宿主 `DesktopNativeRuntime.Bind`。
- 不可映射的 op（含需要中文名→引擎 id 绑定的 `keyword.grant`）整条退回旧快照路径，
  不做半截转换；两端共用同一份转换结果，避免宿主与联机包语义漂移。
- 实测：部署时“获得 +2+2”在外部与内嵌服务端都从印刷值 2/3 变成 **4/5**。

## 引擎接入

- 合并引擎 `origin/main` 的 `7655007`（外部服务端额外可引用程序集）。本地 v4 分支的
  Android 求值器与桌饰改动保留，未推送上游。
- 客户端 `Orc.Manager` 引用改指引擎统一产物槽：旧路径留着 10-28 的 dll，会报
  “`SpawnRequest` 没有 `ScriptAssemblies`”这种看似接口不存在的错。

## 文档

新增单页手册 [AI 造卡手册](../AI_DSL_CARD_AUTHORING.md)：DSL v1 封闭语法、目录节点、
错误码、MCP 创作序列、验证命令与已知边界，面向让 AI 直接写 DSL 做卡。

## 安装与升级

- Windows：从 rc.2 构建（`D245934E4945…`）提供增量补丁；其它构建下载完整 ZIP 解压到新目录。
- Android：本版重出 APK，versionCode 27 → 28，签名延续 Godot 内置 debug 证书，
  可覆盖安装、保留应用数据。arm64-v8a 与 x86_64 双架构。
  更新器仍不自动下载 APK：点击提示打开 Release 手动安装。

## 验证与边界

- 客户端完整回归：DSL + 工坊 + 联机 + DIY 相关 **273/273 通过**。
- 引擎重建：0 错误；发版前一致性核对 `CONSISTENCY_OK`。
- 仍未覆盖：需要事件载荷/复杂条件的文本效果（如“对敌方单位造成伤害后”）不在本版转换范围，
  仍走旧快照路径；这类效果要显式写 program 或用积木 Inspector。
- DSL 文本视图编辑的是结构化文档的文本投影，触发时机由模板/`mounts` 决定，不写在 DSL 里。
