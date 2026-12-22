# 构建
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY Directory.Packages.props nuget.config ./
COPY src/SanTask.Domain/SanTask.Domain.csproj src/SanTask.Domain/
COPY src/SanTask.Application/SanTask.Application.csproj src/SanTask.Application/
COPY src/SanTask.WebApi/SanTask.WebApi.csproj src/SanTask.WebApi/
RUN dotnet restore src/SanTask.WebApi/SanTask.WebApi.csproj

COPY . .
RUN dotnet publish src/SanTask.WebApi/SanTask.WebApi.csproj -c Release -o /app/publish --no-restore

# 运行
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:19192
EXPOSE 19192
ENTRYPOINT ["dotnet", "SanTask.WebApi.dll"]