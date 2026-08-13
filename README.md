# 定时休眠

一款小巧、清晰、可迁移的 Windows 定时休眠工具。

## 功能

- 30 分钟、1 小时、2 小时、4 小时快捷选择
- 支持 1 分钟到 720 小时的自定义时长
- 倒计时精确显示到秒
- 关闭程序或锁屏后，计划仍由 Windows 任务计划程序执行
- 重新打开程序后，自动读回已有计划，可修改或取消
- 休眠恢复或重新切回窗口后自动核对执行结果，不会长期停在“正在处理”
- 识别已错过、已停用、执行中和执行失败等状态
- Windows 响应较慢时会停止重复写入并允许安全关闭，避免界面长时间卡住
- 自动检测 Windows 休眠能力，并可引导启用休眠
- 单文件、单进程 EXE，无需安装或下载额外运行库

## 下载与使用

前往 [Releases](https://github.com/Heo7n/hibernate-timer-windows/releases) 下载最新的
`HibernateTimer-Windows-v1.1.2.exe`，复制到任意目录后双击运行。

支持 Windows 10/11。创建普通休眠计划不需要管理员权限；只有启用系统休眠功能时，Windows 才会请求管理员许可。

> 本项目暂未使用商业代码签名证书。首次从浏览器下载时，Windows 可能显示“未知发布者”。

## 关闭程序后会怎样？

关闭窗口会真正退出本工具，不会驻留后台。已设置的计划保存在 Windows 任务计划程序中，因此程序退出后仍会执行；重新打开本程序，会重新读取并显示同一个计划。

## 使用限制

- 关机或注销时计划不会执行。
- 电脑处于睡眠状态时，能否按时唤醒取决于 Windows 电源设置和硬件支持。
- 错过计划后不会立即补执行。
- 手动更改系统时间或时区，会改变计划对应的实际等待时长。

## 从源码构建

在 Windows PowerShell 5.1 中运行：

```powershell
.\build.ps1
```

生成文件位于 `dist\HibernateTimer-Windows-v1.1.2.exe`。

项目使用 Windows 10/11 自带的 .NET Framework WPF 和 C# 编译器，不需要下载第三方依赖。生成物是真正的原生单进程启动流程，不会解包或启动 PowerShell 子进程。

## 安全设计

- 休眠动作固定为 `%SystemRoot%\System32\shutdown.exe /h`，不接受外部命令参数。
- 读取、覆盖或删除任务前，会验证所属用户、动作、触发器数量和项目标记。
- 任务提交异常后会重新读取实际状态，不会盲目重复提交。
- 任务提交后只有读回验证成功，才会显示为已生效。
- 取消和清除操作完成后会再次读取确认。
- “清除记录”不能删除仍活动、正在执行或已停用的计划。

## 项目结构

```text
assets/                 应用图标
docs/                   说明文档图片
src/App.cs              程序入口与单实例控制
src/MainWindow.xaml     WPF 界面
src/MainWindow.cs       界面交互与状态呈现
src/SchedulerManager.cs Windows 任务计划逻辑
src/Models.cs           状态模型与休眠能力检测
src/app.manifest        Windows 与高 DPI 声明
build.ps1               本地构建脚本
```

## 许可证

[MIT License](LICENSE)
