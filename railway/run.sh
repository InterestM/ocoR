#!/bin/sh
# 把游戏文本的更新同步到 ParaTranz（SyncParatranz.cs），再把 state/manifest.json 提交推送回 InterestM/ocoR。
# 变量：GITHUB_TOKEN（InterestM 建的 fine-grained token，只对 InterestM/ocoR 有 Contents 读写权限）；
#       PARATRANZ_TOKEN、PARATRANZ_PROJECT_ID；
#       SYNC_ARGS（可选：给之后的运行加 --dry-run、--init-from-current 或 --repair-missing，用完要删掉）。
set -eu
: "${GITHUB_TOKEN:?}" "${PARATRANZ_TOKEN:?}" "${PARATRANZ_PROJECT_ID:?}"

repo=/tmp/ocor
rm -rf "$repo"
git clone -q --depth 1 "https://x-access-token:${GITHUB_TOKEN}@github.com/InterestM/ocoR.git" "$repo"
cd "$repo"
# 公开仓库 clone 时 GitHub 不验证 token：先试推一次（--dry-run 不改动任何东西），token 无效或过期就在同步之前停下，
# 不然会上传了却推不上 manifest，之后每次都重做
git push -q --dry-run origin HEAD:main

# 同步失败时 manifest 里也记下了成功的部分，照样提交（和原来工作流的 if: always() 一样），下次只重做没成功的
status=0
dotnet run SyncParatranz.cs -- ${SYNC_ARGS:-} || status=$?

git add state/manifest.json
if git diff --cached --quiet; then
    echo "manifest 无变化，跳过提交"
else
    git -c user.name="ocor-sync" -c user.email="ocor-sync@railway.invalid" \
        commit -q -m "chore(sync): update MLTD text manifest"
    git push -q origin HEAD:main
    echo "Pushed $(git rev-parse --short HEAD)"
fi
exit "$status"
