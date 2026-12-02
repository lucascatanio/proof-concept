# Uma única imagem contendo TODOS os microsserviços (cada um publicado em /app/<Projeto>).
# O docker-compose escolhe qual executar via "command". Assim o build acontece uma vez só.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY shared/ shared/
COPY orchestration/src/ orchestration/src/
COPY choreography/src/ choreography/src/
RUN set -e; \
    for csproj in $(find orchestration/src choreography/src -name '*Service.csproj' -o -name '*Orchestrator.csproj'); do \
        name=$(basename "$csproj" .csproj); \
        echo ">> publicando $name"; \
        dotnet publish "$csproj" -c Release -o "/app/$name" --nologo -p:UseAppHost=false; \
    done

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app /app
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080
