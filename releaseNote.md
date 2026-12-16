## What's Changed in 2.339.1
* Fix `config.cmd --runasservice` on Windows failing with `PlatformNotSupportedException` by moving the `System.*` packages back to 10.0.x, which still ship net8.0 builds (#4929) by @salmanmkc in https://github.com/actions/runner/pull/4943
* Update Docker to v29.10.2 in the runner image by @github-actions[bot] in https://github.com/actions/runner/pull/4940
* Update container hooks to v0.9.1, fixing the k8s-novolume workspace copy regressions from 0.9.0 (#4928, #4939) by @salmanmkc in https://github.com/actions/runner-container-hooks/releases/tag/v0.9.1

## What's Changed
* Bump @typescript-eslint/eslint-plugin from 8.71.0 to 8.71.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4769
* Update Docker to v29.9.0 and Buildx to v0.38.0 by @github-actions[bot] in https://github.com/actions/runner/pull/4771
* Bump Azure.Storage.Blobs from 12.30.0 to 12.30.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4765
* Bump System.Formats.Asn1 and System.Security.Cryptography.Pkcs by @dependabot[bot] in https://github.com/actions/runner/pull/4777
* Bump github/codeql-action from 4.38.2 to 4.38.3 by @dependabot[bot] in https://github.com/actions/runner/pull/4772
* Bump xunit.runner.visualstudio from 4.0.0 to 4.0.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4773
* Stop fallback to old messagelistener on github.com by @TingluoHuang in https://github.com/actions/runner/pull/4785
* Bump @typescript-eslint/eslint-plugin from 8.71.1 to 8.71.2 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4787
* Bump System.Security.Cryptography.ProtectedData from 10.0.11 to 10.0.13 by @dependabot[bot] in https://github.com/actions/runner/pull/4780
* Update Docker to v29.9.1 by @github-actions[bot] in https://github.com/actions/runner/pull/4791
* Bump github/codeql-action from 4.38.3 to 4.39.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4792
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4793
* Update dotnet sdk to latest version @8.0.426 by @github-actions[bot] in https://github.com/actions/runner/pull/4795
* fix: update file paths for update.finished in scripts and SelfUpdater by @TingluoHuang in https://github.com/actions/runner/pull/4797
* Fix GitHub context inheritance in embedded execution contexts by @TingluoHuang in https://github.com/actions/runner/pull/4799
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4800
* Update Docker to v29.9.2 and Buildx to v0.38.1 by @github-actions[bot] in https://github.com/actions/runner/pull/4801
* Bump @typescript-eslint/parser from 8.71.2 to 8.72.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4804
* Bump @typescript-eslint/eslint-plugin from 8.71.2 to 8.72.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4805
* Update dotnet sdk to latest version @8.0.427 by @github-actions[bot] in https://github.com/actions/runner/pull/4821
* Bump undici from 6.29.0 to 6.29.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4824
* Bump github/codeql-action from 4.39.0 to 4.39.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4813
* Bump docker/login-action from 4.6.0 to 4.7.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4814
* Record broker websocket connection error messages by @TingluoHuang in https://github.com/actions/runner/pull/4826
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4832
* Bump @typescript-eslint/parser from 8.72.0 to 8.72.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4828
* Bump @typescript-eslint/eslint-plugin from 8.72.0 to 8.72.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4827
* Bump System.Threading.Channels from 10.0.10 to 10.0.14 by @dependabot[bot] in https://github.com/actions/runner/pull/4825
* chore(runner): remove bundled node20 by @salmanmkc in https://github.com/actions/runner/pull/4836
* Bump github/codeql-action from 4.39.1 to 4.39.2 by @dependabot[bot] in https://github.com/actions/runner/pull/4839
* Update Docker to v29.9.3 and Buildx to v0.38.2 by @github-actions[bot] in https://github.com/actions/runner/pull/4842
* Bump docker/login-action from 4.7.0 to 4.8.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4844
* Bump github/codeql-action from 4.39.2 to 4.39.3 by @dependabot[bot] in https://github.com/actions/runner/pull/4843
* Avoid error logging for successful WebSocket upgrades by @Copilot in https://github.com/actions/runner/pull/4848
* Bump Microsoft.AspNetCore.WebUtilities from 8.0.25 to 8.0.34 by @dependabot[bot] in https://github.com/actions/runner/pull/4849
* Bump Microsoft.NET.Test.Sdk from 17.14.1 to 17.14.2 by @dependabot[bot] in https://github.com/actions/runner/pull/4850
* Bump System.Formats.Asn1 and System.Security.Cryptography.Pkcs by @dependabot[bot] in https://github.com/actions/runner/pull/4852
* Bump System.Security.Cryptography.ProtectedData from 10.0.13 to 11.0.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4853
* Update Buildx to v0.39.0 by @github-actions[bot] in https://github.com/actions/runner/pull/4863
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4864
* Update dotnet sdk to latest version @8.0.428 by @github-actions[bot] in https://github.com/actions/runner/pull/4865
* Bump @typescript-eslint/parser from 8.72.1 to 8.72.2 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4859
* Bump System.Text.Encoding.CodePages from 10.0.12 to 11.0.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4856
* Bump @typescript-eslint/eslint-plugin from 8.72.1 to 8.72.2 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4858
* Bump System.Threading.Channels from 10.0.14 to 11.0.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4857
* Bump System.ServiceProcess.ServiceController from 10.0.9 to 11.0.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4854
* Bump System.ServiceProcess.ServiceController from 10.0.3 to 11.0.0 by @dependabot[bot] in https://github.com/actions/runner/pull/4868
* Bump @stylistic/eslint-plugin from 5.10.0 to 6.0.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4867
* Bump @stylistic/eslint-plugin from 6.0.0 to 6.0.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4873
* Bump lint-staged from 17.6.0 to 17.6.1 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4872
* Add `X-Is-Retry` for retry requests. by @TingluoHuang in https://github.com/actions/runner/pull/4884
* Bump Azure.Storage.Blobs from 12.30.1 to 12.30.2 by @dependabot[bot] in https://github.com/actions/runner/pull/4885
* Update Docker to v29.10.0 and Buildx to v0.39.1 by @github-actions[bot] in https://github.com/actions/runner/pull/4883
* Bump @typescript-eslint/eslint-plugin from 8.72.2 to 8.73.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4876
* Bump @typescript-eslint/parser from 8.72.2 to 8.73.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4875
* Bump github/codeql-action from 4.39.3 to 4.39.4 by @dependabot[bot] in https://github.com/actions/runner/pull/4886
* Bump lint-staged from 17.6.1 to 17.6.2 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4889
* Install libatomic so Node.js 25+ works in the runner image and on self-hosted Linux runners by @yooknee in https://github.com/actions/runner/pull/4640
* Update Docker to v29.10.1 by @github-actions[bot] in https://github.com/actions/runner/pull/4895
* Update container hooks to v0.9.0 for both Kubernetes variants by @nikola-jokic in https://github.com/actions/runner/pull/4906
* Bump Microsoft.DevTunnels.Connections from 1.3.60 to 1.3.85 by @dependabot[bot] in https://github.com/actions/runner/pull/4905
* Bump lint-staged from 17.6.2 to 17.6.3 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4904
* Bump cross-spawn from 7.0.6 to 7.1.2 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4899
* Bump @typescript-eslint/eslint-plugin from 8.73.0 to 8.74.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4892
* Bump github/codeql-action from 4.39.4 to 4.39.5 by @dependabot[bot] in https://github.com/actions/runner/pull/4896
* Bump @typescript-eslint/parser from 8.73.0 to 8.74.0 in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4893
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4914
* Bump xunit.runner.visualstudio from 4.0.1 to 4.0.2 by @dependabot[bot] in https://github.com/actions/runner/pull/4913
* Bump glob and eslint in /src/Misc/expressionFunc/hashFiles by @dependabot[bot] in https://github.com/actions/runner/pull/4912
* Bump System.Formats.Asn1 and System.Security.Cryptography.Pkcs by @dependabot[bot] in https://github.com/actions/runner/pull/4920
* Bump System.Threading.Channels from 11.0.0 to 11.0.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4924
* Bump System.Text.Encoding.CodePages from 11.0.0 to 11.0.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4923
* Bump System.Security.Cryptography.ProtectedData from 11.0.0 to 11.0.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4921
* Bump System.ServiceProcess.ServiceController from 11.0.0 to 11.0.1 by @dependabot[bot] in https://github.com/actions/runner/pull/4922
* chore: update Node versions by @github-actions[bot] in https://github.com/actions/runner/pull/4925
* Migrate hashFiles to ESLint 10 by @dependabot[bot] in https://github.com/actions/runner/pull/4624
* Bump System.Text.Json from 10.0.9 to 10.0.16 by @dependabot[bot] in https://github.com/actions/runner/pull/4927


**Full Changelog**: https://github.com/actions/runner/compare/v2.338.2...v2.339.0

_Note: Actions Runner follows a progressive release policy, so the latest release might not be available to your enterprise, organization, or repository yet.
To confirm which version of the Actions Runner you should expect, please view the download instructions for your enterprise, organization, or repository.
See https://docs.github.com/en/enterprise-cloud@latest/actions/hosting-your-own-runners/adding-self-hosted-runners_

## Windows x64

We recommend configuring the runner in a root folder of the Windows drive (e.g. "C:\actions-runner"). This will help avoid issues related to service identity folder permissions and long file path restrictions on Windows.

The following snipped needs to be run on `powershell`:

```powershell
# Create a folder under the drive root
mkdir \actions-runner ; cd \actions-runner
# Download the latest runner package
Invoke-WebRequest -Uri https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-win-x64-<RUNNER_VERSION>.zip -OutFile actions-runner-win-x64-<RUNNER_VERSION>.zip
# Extract the installer
Add-Type -AssemblyName System.IO.Compression.FileSystem ;
[System.IO.Compression.ZipFile]::ExtractToDirectory("$PWD\actions-runner-win-x64-<RUNNER_VERSION>.zip", "$PWD")
```

## Windows arm64

We recommend configuring the runner in a root folder of the Windows drive (e.g. "C:\actions-runner"). This will help avoid issues related to service identity folder permissions and long file path restrictions on Windows.

The following snipped needs to be run on `powershell`:

```powershell
# Create a folder under the drive root
mkdir \actions-runner ; cd \actions-runner
# Download the latest runner package
Invoke-WebRequest -Uri https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-win-arm64-<RUNNER_VERSION>.zip -OutFile actions-runner-win-arm64-<RUNNER_VERSION>.zip
# Extract the installer
Add-Type -AssemblyName System.IO.Compression.FileSystem ;
[System.IO.Compression.ZipFile]::ExtractToDirectory("$PWD\actions-runner-win-arm64-<RUNNER_VERSION>.zip", "$PWD")
```

## OSX x64

```bash
# Create a folder
mkdir actions-runner && cd actions-runner
# Download the latest runner package
curl -O -L https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-osx-x64-<RUNNER_VERSION>.tar.gz
# Extract the installer
tar xzf ./actions-runner-osx-x64-<RUNNER_VERSION>.tar.gz
```

## OSX arm64 (Apple silicon)

```bash
# Create a folder
mkdir actions-runner && cd actions-runner
# Download the latest runner package
curl -O -L https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-osx-arm64-<RUNNER_VERSION>.tar.gz
# Extract the installer
tar xzf ./actions-runner-osx-arm64-<RUNNER_VERSION>.tar.gz
```

## Linux x64

```bash
# Create a folder
mkdir actions-runner && cd actions-runner
# Download the latest runner package
curl -O -L https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-linux-x64-<RUNNER_VERSION>.tar.gz
# Extract the installer
tar xzf ./actions-runner-linux-x64-<RUNNER_VERSION>.tar.gz
```

## Linux arm64

```bash
# Create a folder
mkdir actions-runner && cd actions-runner
# Download the latest runner package
curl -O -L https://github.com/actions/runner/releases/download/v<RUNNER_VERSION>/actions-runner-linux-arm64-<RUNNER_VERSION>.tar.gz
# Extract the installer
tar xzf ./actions-runner-linux-arm64-<RUNNER_VERSION>.tar.gz
```

## Using your self hosted runner

For additional details about configuring, running, or shutting down the runner please check out our [product docs.](https://help.github.com/en/actions/automating-your-workflow-with-github-actions/adding-self-hosted-runners)

## SHA-256 Checksums

The SHA-256 checksums for the packages included in this build are shown below:

- actions-runner-win-x64-<RUNNER_VERSION>.zip <!-- BEGIN SHA win-x64 --><WIN_X64_SHA><!-- END SHA win-x64 -->
- actions-runner-win-arm64-<RUNNER_VERSION>.zip <!-- BEGIN SHA win-arm64 --><WIN_ARM64_SHA><!-- END SHA win-arm64 -->
- actions-runner-osx-x64-<RUNNER_VERSION>.tar.gz <!-- BEGIN SHA osx-x64 --><OSX_X64_SHA><!-- END SHA osx-x64 -->
- actions-runner-osx-arm64-<RUNNER_VERSION>.tar.gz <!-- BEGIN SHA osx-arm64 --><OSX_ARM64_SHA><!-- END SHA osx-arm64 -->
- actions-runner-linux-x64-<RUNNER_VERSION>.tar.gz <!-- BEGIN SHA linux-x64 --><LINUX_X64_SHA><!-- END SHA linux-x64 -->
- actions-runner-linux-arm64-<RUNNER_VERSION>.tar.gz <!-- BEGIN SHA linux-arm64 --><LINUX_ARM64_SHA><!-- END SHA linux-arm64 -->
