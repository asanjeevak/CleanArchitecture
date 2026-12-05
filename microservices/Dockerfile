FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG SERVICE_PROJECT
WORKDIR /src
COPY Directory.Build.props ./
COPY microservices/ ./microservices/
RUN dotnet restore "microservices/${SERVICE_PROJECT}"
RUN dotnet publish "microservices/${SERVICE_PROJECT}" --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
ARG SERVICE_DLL
ENV SERVICE_DLL=${SERVICE_DLL}
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["sh", "-c", "exec dotnet /app/$SERVICE_DLL"]