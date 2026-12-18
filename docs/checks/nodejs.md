# Node.js Connection Check

## What is this check for?

Make sure the built-in node.js has access to GitHub.com or GitHub Enterprise Server.

The runner packages for x64 and arm64 include Node.js 24 and 26 under `<runner_root>/externals/`.

JavaScript actions with `runs.using: node26` run on the bundled Node.js 26 runtime. Actions declaring `node12`, `node16`, `node20`, or `node24` run on the bundled Node.js 24 runtime. The `FORCE_JAVASCRIPT_ACTIONS_TO_NODE24` and `ACTIONS_ALLOW_USE_UNSECURE_NODE_VERSION` migration settings no longer affect runtime selection.

The runner's own internal operations (for example `hashFiles()` and this check) also use Node.js 24. The temporary `ACTIONS_RUNNER_FORCED_INTERNAL_NODE_VERSION=node20` fallback has been removed; this environment variable no longer changes the internal runtime.

Node.js 26 actions in Linux job containers require the [runtime libraries documented in the Linux prerequisites](../start/envlinux.md#nodejs-dependencies).

> Not the `node` from `$PATH`

## What is checked?

- Make HTTPS GET to https://api.github.com or https://myGHES.com/api/v3 using node.js, make sure it gets 200 response code.

## How to fix the issue?

### 1. Check the common network issue
  
  > Please check the [network doc](./network.md)

### 2. SSL certificate related issue

  If you are seeing `Https request failed due to SSL cert issue` in the log, it means the `node.js` can't connect to the GitHub server due to SSL handshake failure.
  > Please check the [SSL cert doc](./sslcert.md)
  
## Still not working?

Contact GitHub customer service or log an issue at https://github.com/actions/runner if you think it's a runner issue.
