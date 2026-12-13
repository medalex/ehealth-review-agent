FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY src/EHealth.ReviewAgent.Api/EHealth.ReviewAgent.Api.csproj EHealth.ReviewAgent.Api/
RUN dotnet restore EHealth.ReviewAgent.Api/EHealth.ReviewAgent.Api.csproj -a $TARGETARCH

COPY src/EHealth.ReviewAgent.Api/ EHealth.ReviewAgent.Api/
RUN dotnet publish EHealth.ReviewAgent.Api/EHealth.ReviewAgent.Api.csproj \
    -c Release -o /out --no-restore -a $TARGETARCH

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
EXPOSE 3011
ENV ASPNETCORE_URLS=http://+:3011
ENTRYPOINT ["dotnet", "EHealth.ReviewAgent.Api.dll"]
