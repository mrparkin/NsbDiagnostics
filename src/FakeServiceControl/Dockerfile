# Build from the repo root:  docker build -f src/FakeServiceControl/Dockerfile -t fake-servicecontrol .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/FakeServiceControl/ src/FakeServiceControl/
RUN dotnet publish src/FakeServiceControl/FakeServiceControl.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:33333
EXPOSE 33333
ENTRYPOINT ["dotnet", "FakeServiceControl.dll"]
