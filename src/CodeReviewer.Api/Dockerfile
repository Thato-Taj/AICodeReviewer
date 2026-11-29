# Multi-stage build for Azure Container Apps.
# Build from the repository root: docker build -f src/CodeReviewer.Api/Dockerfile -t ai-code-reviewer .

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["src/CodeReviewer.Api/CodeReviewer.Api.csproj", "src/CodeReviewer.Api/"]
RUN dotnet restore "src/CodeReviewer.Api/CodeReviewer.Api.csproj"

COPY . .
WORKDIR "/src/src/CodeReviewer.Api"
RUN dotnet publish "CodeReviewer.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "CodeReviewer.Api.dll"]