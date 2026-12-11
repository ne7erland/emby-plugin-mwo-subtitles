# MWO 中文字幕库 · Emby 字幕插件

这是一个 [Emby Server](https://emby.media/) 字幕提供器插件，用来从 [mwo.me](https://mwo.me/) 中文字幕库搜索并下载字幕。

插件会在 Emby 的字幕搜索里增加提供器 **MWO 中文字幕库**，支持电影和剧集，可下载简体、繁体、简英双语和英文字幕。

## 功能

- 按 Emby 中的片名、年份、IMDb、季集信息搜索字幕
- 支持电影和剧集字幕
- 支持简体、繁体、简英双语、英文字幕
- 可选账号登录，使用注册用户下载配额
- 不填账号也可匿名下载（受站点匿名配额限制）
- 账号密码保存在 Emby 插件配置中，源码不会写死凭据

## 安装

### 1. 获取插件

任选一种方式：

- 从 [Releases](../../releases) 下载 `Emby.Plugin.MwoSubtitles-v1.0.0.zip`
- 或者从源码自行构建，见下方“从源码构建”

### 2. 安装 DLL

解压后得到：

```text
Emby.Plugin.MwoSubtitles.dll
```

把它复制到 Emby 的插件目录：

| 环境 | 插件目录 |
| --- | --- |
| Windows | `%APPDATA%\Emby-Server\programdata\plugins` |
| Linux | `/var/lib/emby/plugins` |
| Docker | `/config/plugins` |

### 3. 重启 Emby Server

重启后插件才会被加载。

### 4. 配置插件

进入 Emby 管理界面：

```text
设置 → 插件 → MWO 中文字幕库
```

建议配置：

- **站点地址**：保持默认 `https://mwo.me`
- **用户名**：你的 mwo.me 用户名；不填则匿名下载
- **密码**：你的 mwo.me 密码，按站点原样填写，包括末尾逗号等特殊字符
- **自动登录**：填写账号后保持开启
- **语言优先级**：默认 `chs,bi,cht,en`
- **最多返回字幕数**：默认 `30`
- **请求超时（秒）**：默认 `15`

### 5. 启用字幕提供器

在 Emby 中进入媒体库设置，找到字幕下载器/字幕提供器设置，勾选 **MWO 中文字幕库**。

不同 Emby 版本的菜单位置可能略有差异，一般位于：

```text
媒体库 → 管理媒体库 → 字幕下载器
```

### 6. 搜索并下载字幕

在 Emby 影片详情页：

```text
字幕 → 搜索字幕 → 选择 MWO 中文字幕库的结果 → 下载
```

插件会显示字幕语言、格式、文件名、季集信息和来源。

## 从源码构建

需要 .NET 8 SDK，目标框架是 `netstandard2.0`，兼容 Emby 4.8.x。

```bash
dotnet build Emby.Plugin.MwoSubtitles/Emby.Plugin.MwoSubtitles.csproj -c Release
```

构建产物：

```text
Emby.Plugin.MwoSubtitles/bin/Release/netstandard2.0/Emby.Plugin.MwoSubtitles.dll
```

## 验证程序

仓库中带有一个临时验证程序，用来直接测试搜索和下载：

```bash
MWO_USER=你的用户名 MWO_PASS=你的密码 \
dotnet run --project Emby.Plugin.MwoSubtitles.Verify/Verify.csproj -c Release
```

> 注意：验证程序只从环境变量读取凭据，不会把账号密码写入源码。

## 配置说明

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| 站点地址 | `https://mwo.me` | 字幕库首页 |
| 用户名 | 空 | mwo.me 用户名，可留空 |
| 密码 | 空 | mwo.me 密码，可留空；请按原样填写特殊字符 |
| 自动登录 | 开启 | 用注册用户配额下载字幕 |
| 语言优先级 | `chs,bi,cht,en` | 简体、简英双语、繁体、英文 |
| 最多返回字幕数 | `30` | 单个影片/剧集的结果上限，范围 1-100 |
| 请求超时（秒） | `15` | 访问站点超时时间，范围 3-60 秒 |
| 详细日志 | 关闭 | 在 Emby 日志中记录搜索与下载状态，不记录密码 |

## 说明

- mwo.me 没有公开 API，插件通过公开网页搜索、详情页和下载直链实现。
- 如果站点页面结构大改，解析规则可能需要更新。
- 下载次数由 mwo.me 控制；匿名和注册用户有不同配额。
- 插件不会在源码、发布包或 Git 历史中保存你的账号、密码、Cookie 或 Token。
