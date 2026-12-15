# Builds one of the .NET hosts: --build-arg APP=ProofCMS.MCP or APP=ProofCMS.Worker.
# Used by docker-compose.yml (profile "apps"); build context is the repo root.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP
ARG TARGETARCH
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# First-party content packages, embedded in ProofCMS.Services at build time.
COPY packages/ packages/
# Publish for the image's Linux architecture only (keeps ONNX Runtime's other native libraries out).
RUN test -n "$APP" \
 && RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo arm64)" \
 && dotnet publish "src/$APP/$APP.csproj" -c Release -r "$RID" --self-contained false -o /app /p:UseAppHost=false \
 && chmod -R a+rX /app   # source files may be private (600); the app runs as a non-root user

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG APP
ENV APP_DLL=$APP.dll \
    DOTNET_gcServer=0 \
    ProofCMS__PublishRoot=/data/published \
    ProofCMS__MediaRoot=/data/media \
    ProofCMS__DataProtectionKeysPath=/data/keys \
    ProofCMS__Embeddings__ModelPath=/models/bge-small-en-v1.5/model.onnx
WORKDIR /app
COPY --from=build /app .
# Mount points owned by the image's non-root user, so new named volumes inherit it.
RUN mkdir -p /data/published /data/media /data/keys /models && chown -R $APP_UID /data
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet \"$APP_DLL\" \"$@\"", "--"]
