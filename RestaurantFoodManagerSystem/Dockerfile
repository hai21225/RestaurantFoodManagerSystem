FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY RestaurantFoodManagerSystem.csproj ./
RUN dotnet restore RestaurantFoodManagerSystem.csproj

# Sao chép mã nguồn để giữ cấu hình máy cá nhân bên ngoài image.
COPY Program.cs ./
COPY Api/ Api/
COPY Application/ Application/
COPY Domain/ Domain/
COPY Infrastructure/ Infrastructure/
COPY Migrations/ Migrations/
COPY appsettings.json ./
COPY Properties/ Properties/
RUN dotnet publish RestaurantFoodManagerSystem.csproj -c Release -o /publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /publish/ ./

RUN install -d -m 0700 -o app -g app /app/data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "RestaurantFoodManagerSystem.dll"]
