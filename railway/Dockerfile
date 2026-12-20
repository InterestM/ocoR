# ocor-sync：Railway 上每小时运行一次的定时任务，做的事见 run.sh。
# 代码在运行时从 GitHub clone，改 SyncParatranz.cs 不用重新部署；只有这个目录变了才需要重新构建镜像。

# 下载和解析由 Roco 完成：固定在一个提交上，Roco 改了接口不会悄悄影响同步；要用新版本时改 ROCO_REF
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS roco
ARG ROCO_REF=0047f9667f87f0da4623a29ee24b535c4a0af491
RUN git clone --filter=blob:none https://github.com/CrackTC/Roco.git /src/roco \
 && git -C /src/roco checkout --detach "$ROCO_REF" \
 && dotnet publish /src/roco/Roco/Roco.csproj -c Release -o /opt/roco

FROM mcr.microsoft.com/dotnet/sdk:10.0
COPY --from=roco /opt/roco /opt/roco
ENV ROCO=/opt/roco/Roco
COPY railway/run.sh /opt/ocor/run.sh
# Railway 不会结束卡住的运行，而上一次没结束时会跳过之后的每一次：超过 2 小时就自己退出（原来的工作流也是 120 分钟）
CMD ["timeout", "2h", "sh", "/opt/ocor/run.sh"]
