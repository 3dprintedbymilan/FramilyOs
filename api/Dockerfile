FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY nuget.config global.json Directory.Build.props ./
COPY src/Framily.Api/Framily.Api.csproj src/Framily.Api/
RUN dotnet restore src/Framily.Api/Framily.Api.csproj
COPY src/Framily.Api src/Framily.Api
RUN dotnet publish src/Framily.Api/Framily.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "Framily.Api.dll"]
