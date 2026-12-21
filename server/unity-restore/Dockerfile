FROM alpine:3.22 AS cli
# Match NuGetForUnity in unity/Packages/packages-lock.json.
ADD --checksum=sha256:e82941e2263073daebf315fbcb727dbc32a9f1757d83cc23c7735fc9c6b8d3e3 https://api.nuget.org/v3-flatcontainer/nugetforunity.cli/4.5.0/nugetforunity.cli.4.5.0.nupkg /cli.zip
RUN unzip -q /cli.zip 'tools/net8.0/any/*'

FROM mcr.microsoft.com/dotnet/runtime:8.0
COPY --from=cli /tools/net8.0/any/ /cli/
ENV NuGetCachePath=/tmp/nuget
WORKDIR /unity
COPY restore.sh /cli/
ENTRYPOINT ["sh", "/cli/restore.sh"]
