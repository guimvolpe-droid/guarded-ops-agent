FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/OpsPilot.Web -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
COPY data/ ./data/
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV Llm__FixturesDir=/app/data/fixtures/replay
EXPOSE 8080
ENTRYPOINT ["dotnet", "OpsPilot.Web.dll"]
