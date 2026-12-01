# LoongArch64 actions-runner 构建说明

本目录承载 LoongArch 版 `actions-runner` 的构建逻辑：以上游 `actions/runner` 的
tag 为基线，叠加一组与 ABI 无关的补丁，再用每个 ABI 自己的配置（SDK / Node.js /
容器镜像）打包。

目标：上游发新版本时，只改配置、重跑 workflow，不再手工 `sed` + `wget` + 两台
机器分别打包。

## 目录结构

```
.github/loongarch/
  abi1.0.env                 # ABI1.0（Loongnix 8.x）参数
  abi2.0.env                 # ABI2.0（Loongnix 23.x）参数
  patches/                   # 与 ABI 无关的源码补丁，按顺序 apply
    0001-constants-architecture.patch
    0002-defineconstants.patch
    0003-runtime-identifiers.patch
    0004-devsh.patch
    0005-externals-node.patch
  build.sh                   # 唯一的构建入口（本地 / CI 共用）
  run-in-container.sh        # 在对应 ABI 的 docker 镜像里跑 build.sh
  release.sh                 # 建 tag + 建 release + 上传资产
.github/workflows/loongarch.yml
```

补丁只负责「让 upstream 认识 linux-loongarch64」；ABI 之间的差异全部在
`abiX.env` 里，因此两个 ABI 的源码树完全相同 —— 这也是发布时「一个 tag 带两个
资产」的前提。

## ABI 配置

| 项目 | abi1.0 | abi2.0 |
|---|---|---|
| 容器镜像 | `cr.loongnix.cn/loongson/loongnix-server:8.4` | `lcr.loongnix.cn/loongnix-server/loongnix-server:23.3` |
| .NET SDK | 8.0.134（LoongArch 无 8.0.4xx） | 8.0.134 |
| SDK 来源 | 内网 ftp 转存到 release asset | `github.com/loongson/dotnet` 转存 |
| Node 20 | 20.19.4（Loongnix 镜像） | 20.20.2（unofficial-builds） |
| Node 24 | **无**，用 22.16.0 桥接（放进 `externals/node24`） | 24.22.1 |

### 关于 ABI1.0 的 node24

Loongnix 的 ABI1.0 只提供到 node 22.16.0，而 runner 2.338.x 的内部 node 默认是
`node24`（`hashFiles()`、`./run.sh --check`、内部 js 脚本都走
`externals/node24/bin/node`），并且服务端正在把 node20 action 强制迁移到 node24。

因此 ABI1.0 默认使用 **bridge**：把 node22.16.0 放进 `externals/node24`。真实
node20 仍在 `externals/node20`。副作用：这些 action 里 `process.version` 显示
`v22.16.0`。

如果确实要「只保留 node20」，把 `abi1.0.env` 里的 `NODE24_VERSION` 置空，并给
runner 的 `.env` 加上：

```
ACTIONS_RUNNER_FORCED_INTERNAL_NODE_VERSION=node20
```

此时任何 `using: node24` 的 action 都会失败，请在部署文档里写清楚。

### SDK 资产准备（一次性）

两个 ABI 的 8.0.134 SDK 是不同二进制，名字里必须带 ABI。把它们上传到 fork 的
release（tag 建议 `loongarch-deps`），文件名要和 `abiX.env` 的 `SDK_URL` 完全一致：

```
dotnet-sdk-8.0.134-linux-loongarch64-abi1.0.tar.gz
dotnet-sdk-8.0.134-linux-loongarch64-abi2.0.tar.gz
```

网页上传即可：Releases → Draft a new release → tag 填 `loongarch-deps` → 上传两个
文件 → 发布。build.sh 下载后会按 `SDK_SHA256` 校验。

## 本地构建

在 LoongArch 物理机上（或用 `run-in-container.sh`）：

```bash
# ABI2.0，直接在当前物理机上构建
./.github/loongarch/build.sh --abi abi2.0 --version 2.338.2

# ABI1.0，必须在 lns8 环境里构建
CACHE_DIR=$PWD/.cache-loongarch \
  ./.github/loongarch/run-in-container.sh --abi abi1.0 --version 2.338.2
```

产物在 `<cache>/out/`：

```
actions-runner-linux-loongarch64-2.338.2-abi2.0.tar.gz
actions-runner-linux-loongarch64-2.338.2-abi2.0.tar.gz.sha256
actions-runner-linux-loongarch64-2.338.2-abi2.0.tar.gz.provenance.txt
```

`provenance.txt` 记录了 upstream tag、SDK 版本与 sha256、node 版本、镜像、
补丁集 hash，用于复核和回滚。

缓存目录（默认 `~/.cache/actions-runner-loongarch`，可用 `CACHE_DIR` 覆盖）：

```
dotnetsdk/<abi>/<sdk version>/  # 解压好的 SDK，含 dev.sh 需要的 .<version> marker
                             # （两个 ABI 的 8.0.134 是不同二进制，按 ABI 分目录）
downloads/netcore2x/...      # externals.sh 的下载缓存
nuget/                       # NUGET_PACKAGES
assets/                      # SDK tarball
out/                         # 产物
work/<abi>-<version>/        # 临时源码树（默认构建后删除，--keep 保留）
```

### Builder 镜像（可选）

lns8 的部分 dnf repo 经常不可达，每次构建都装一遍依赖也慢。可以预装好依赖后做成
镜像：

```bash
docker run --name bld-abi1 cr.loongnix.cn/loongson/loongnix-server:8.4 \
  bash -c 'dnf -y install --setopt=skip_if_unavailable=1 \
    git tar patch findutils which libicu ca-certificates glibc-langpack-en'
docker commit bld-abi1 loongarch-builder:abi1.0

BUILDER_IMAGE=loongarch-builder:abi1.0 \
  ./.github/loongarch/run-in-container.sh --abi abi1.0
```

设置 `BUILDER_IMAGE` 后 wrapper 会跳过 dnf。CI 里没有这层 wrapper，runner 容器
本身就要预装上述依赖。

## CI 前置条件

1. **两个自托管 runner**，分别跑在 ABI 容器里，label 至少要包含：

   ```
   [self-hosted, linux, loongarch64, abi1.0]
   [self-hosted, linux, loongarch64, abi2.0]
   ```

   用 `config.sh --disableupdate` 注册。runner 自更新的下载地址会指向注册仓库的
   release，而 ABI 资产只在 `chenguohui/runner` 发布，自动更新会失败。

2. **共享缓存目录**：两个容器把宿主机同一个目录挂到同一个路径（默认
   `/srv/loongarch-cache`，可用仓库变量 `LOONGARCH_CACHE_DIR` 覆盖）。build job
   把产物写进 `$CACHE/out`，release job 从同一路径读取 —— 这样就不需要
   `upload-artifact`（JS action），bootstrap 阶段也能跑。

3. **代理**：容器内没有网络配置，需要把 `http_proxy` / `https_proxy` /
   `no_proxy` 写进镜像的 `/etc/environment` 或 runner 的 `.env`。
   `no_proxy` 必须包含 `*.loongnix.cn,10.140.*`，否则内网 ftp / NuGet 会绕道。

4. **镜像里需要**：`git curl tar patch which libicu glibc-langpack-en`（`libicu` 缺失时 .NET SDK
   直接 abort；缺 `glibc-langpack-en` 时 MSBuild 捕获的 git 输出会混入 locale
   警告，导致 `BuildConstants.cs` 编译失败），release 所在的 runner 还需要 `jq`。`run-in-container.sh` 会
   `dnf install` 这些包；自托管 runner 的容器建议预热一次。

5. **仓库设置**：
   - Actions 已启用（fork 默认不启用）；
   - 默认分支上要有 `.github/workflows/loongarch.yml`，`workflow_dispatch` 才会
     出现；
   - 新建 environment `loongarch-release` 并加 required reviewers；
   - **不要**给这个仓库加 `pull_request` 触发的自托管 job。

6. **Bootstrap**：如果现有 ABI1.0 runner 是 2.337.0 那个只有 `externals/node22`
   的包，它跑不了 JS action（`checkout`、`upload-artifact`）。本 workflow 全部
   用 `run:` 步骤，所以它可以完成任务，产物落在共享缓存里；装上 bridge 版
   runner 之后 JS action 才恢复正常。

## 发布规则

- tag：`v<version>-loongarch64`，指向「上游 tag + 补丁」的快照 commit；
- 一个 release 带两个 ABI 资产 + 各自的 `.sha256` / `.provenance.txt`；
- 默认 **draft**，人工确认后再发布；
- 若将来某个 ABI 必须改代码（补丁集不同），用
  `release.sh --tag-suffix -abi1.0` 单独发，两个 tag 分别对应各自快照。

## 升级 runbook

1. 每周一 03:00 UTC 的 `upstream-check` job 检查上游 tag，发现新版本会开
   issue（不自动构建）。
2. 手动触发 **LoongArch release**：`version=2.339.0, abi=both, publish=false`。
3. 失败基本只有一种：`patch does not apply`。到对应 ABI 的 runner 上：

   ```bash
   cd <work>   # build.sh --keep 会保留
   git apply --reject patches/000x-....patch
   # 修改 .rej 对应的源码，重新生成 patch
   git diff -- <files> > .github/loongarch/patches/000x-....patch
   ```

   同时检查 `abiX.env`：SDK 版本（取 LoongArch 最新 8.0.1xx）、node 版本（跟随
   上游 NODE20/NODE24 版本，ABI1.0 注意 node24 仍然只能桥接）。
4. 冒烟通过后再次触发，`publish=true` 发布。

## 已知限制

- ABI1.0 / ABI2.0 产物不能混用（glibc 基线不同，SDK 也是两份不同二进制）。
- ABI1.0 没有真正的 node24；bridge 的兼容性需按实际 action 验证。
- 暂不做 `linux-musl-loongarch64`（alpine）；`abiX.env` 预留了 `FLAVOR`，将来
  增加 `alpine` 配置即可。
- 自托管 runner 跑在公共 fork 上：只允许 `workflow_dispatch` / `schedule`，
  不要开放 PR 触发。
- 产物里的 node 依赖 `libatomic.so.1`，目标机需要安装 `libatomic`（Loongnix 默认
  自带；极简容器里要显式安装）。

## 排错

| 现象 | 原因 |
|---|---|
| `Couldn't find a valid ICU package` | 镜像缺 `libicu` |
| `which: command not found` | 镜像缺 `which`（dev.sh 依赖） |
| `dotnet-install.sh` 404 | `_dotnetsdk/<ver>` 缺 `.<ver>` marker，build.sh 会补 |
| `patch does not apply` | 上游改了同一处，需要刷新 patch |
| node 下载失败 | 容器无代理；设置 `http(s)_proxy`，或把 tarball 预置进 `<cache>/downloads` |
| `Runner.Listener --version` 失败 | 产物与当前 ABI 不匹配，或运行时缺依赖 |
| `BuildConstants.cs` 报 `CS1010: Newline in constant` | 镜像缺 `glibc-langpack-en`，MSBuild 把 locale 警告混进了 `git rev-parse HEAD` 的输出 |
| lns8 `dnf` 报 `sigaction(SIGINT,,) error` | 某些 repo 元数据不可达，安装时加 `--setopt=skip_if_unavailable=1` |
| `tar` 报 `Assertion ... nss-systemd ... Aborted` | 容器有 nss-systemd 但没有 systemd；build.sh 已通过 `TAR_OPTIONS=--numeric-owner` 规避 |
