FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831
WORKDIR /repo/tools/InvoiceDemo
COPY vendor/nuget/ /repo/vendor/nuget/
COPY tools/InvoiceDemo/nuget.config ./nuget.config
COPY tools/InvoiceDemo/InvoiceDemo.csproj .
RUN dotnet restore --configfile nuget.config

COPY tools/InvoiceDemo/Program.cs .

RUN dotnet build --no-restore

RUN mkdir -p /app/output

ENTRYPOINT ["dotnet", "run"]
