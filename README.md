# MLTD → ParaTranz 文本同步

`SyncParatranz.cs`（.NET 10 的单文件程序，`dotnet run` 直接运行）把游戏里新增或变更的文本同步到 ParaTranz：gtx 文本表（`*.gtx.unity3d`）、
THEATER TALK PARTY☆ 的对话（`event_unit_talk_<id>.unity3d`）和歌词（`scrobj_*.unity3d`）。
资源 index、下载和解析由 [Roco](https://github.com/CrackTC/Roco) 完成，这里只决定处理哪些包、
记录 manifest、上传 ParaTranz。

- gtx 和 TALK PARTY 按 `state/manifest.json` 记录的 bundle hash/size 找出新增或变更的包，转换后新建或更新
  ParaTranz 上的文件；文本没变（manifest 里的 `text` 和 Roco 报告的 TextHash 一致）就不重新上传。
  gtx 每个 TextAsset 一个文件（`cd_jp.gtx.csv`）；TALK PARTY 每个对话一个文件（`event_unit_talk_876.csv`，
  key 为 `event_unit_talk_876_005`，即命令在对话里的序号）。
- 歌词每首歌一个文件（`scrobj_aftspt_lyrics.gtx.csv`），ParaTranz 上已有同名文件就跳过。

同步在 Railway 上每小时运行一次（定时任务 `ocor-sync`，UTC 每小时第 1 分钟），做法见 [railway/](railway/)：
镜像在 `railway/Dockerfile` 的 `ROCO_REF` 指定的提交上构建 Roco，要换 Roco 版本时改 `ROCO_REF`；
每次运行由 `railway/run.sh` clone 本仓库、运行同步，再把 `state/manifest.json` 提交推送回来。
要用的变量（`GITHUB_TOKEN`、`PARATRANZ_TOKEN`、`PARATRANZ_PROJECT_ID`，以及临时加参数用的 `SYNC_ARGS`）写在 `run.sh` 开头。

## 本地运行

需要 .NET 10 SDK。在仓库根目录运行（manifest 在 `state/`，下载和转换的文件在 `.work/`）：

```bash
git clone https://github.com/CrackTC/Roco.git ../Roco
dotnet publish ../Roco/Roco/Roco.csproj -c Release -o ../roco
export ROCO=../roco/Roco PARATRANZ_TOKEN=... PARATRANZ_PROJECT_ID=...
dotnet run SyncParatranz.cs -- --dry-run     # 只看本次要处理什么
dotnet run SyncParatranz.cs                  # 同步
```

- `--dry-run`：只打印要处理的包，不下载不上传（没有 token 时也能用，只是不和网站比对歌词）。
- `--init-from-current`：把当前 index 里的包都记成已同步，不下载不上传。
- `--repair-missing`：补传 manifest 记着、但 ParaTranz 上没有的文件。

`ROCO` 不设时用 PATH 上的 `Roco`。
