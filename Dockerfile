FROM node:22-alpine AS ui-build
WORKDIR /ui
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
COPY --from=ui-build /ui/dist ./CleanArchitecture/wwwroot
RUN dotnet restore CleanArchitecture/CleanArchitecture.Api.csproj --runtime linux-x64
RUN dotnet tool restore
RUN dotnet publish CleanArchitecture/CleanArchitecture.Api.csproj --configuration Release --runtime linux-x64 --self-contained false --no-restore --output /app/publish
RUN mkdir -p /out && \
    ASPNETCORE_ENVIRONMENT=Development Database__Provider=SqlServer ConnectionStrings__DefaultConnection='Server=localhost;Database=BuildOnly;Integrated Security=True;TrustServerCertificate=True' dotnet tool run dotnet-ef migrations bundle --project CleanArchitecture.Infrastructure/CleanArchitecture.Infrastructure.csproj --startup-project CleanArchitecture/CleanArchitecture.Api.csproj --configuration Release --output /out/efbundle-sqlserver --self-contained --runtime linux-x64 && \
    ASPNETCORE_ENVIRONMENT=Development Database__Provider=PostgreSql ConnectionStrings__DefaultConnection='Host=localhost;Database=BuildOnly;Username=build;Password=BuildOnly' dotnet tool run dotnet-ef migrations bundle --project CleanArchitecture.Infrastructure/CleanArchitecture.Infrastructure.csproj --startup-project CleanArchitecture/CleanArchitecture.Api.csproj --configuration Release --output /out/efbundle-postgresql --self-contained --runtime linux-x64

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=build /out/efbundle-sqlserver ./efbundle-sqlserver
COPY --from=build /out/efbundle-postgresql ./efbundle-postgresql
COPY deploy/run-migrations.sh ./run-migrations.sh
RUN chmod +x ./efbundle-sqlserver ./efbundle-postgresql ./run-migrations.sh
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "CleanArchitecture.Api.dll"]