FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ShopOrders.Server/ ShopOrders.Server/
RUN dotnet publish ShopOrders.Server -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV PORT=80
ENV DB_PATH=/tmp/orders.db
ENTRYPOINT ["dotnet", "ShopOrders.Server.dll"]
