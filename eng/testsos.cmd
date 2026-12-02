@echo off
"%~dp0..\.dotnet\dotnet.exe" test --no-build --project "%~dp0..\src\tests\SOS.Tests\SOS.Tests.csproj" %*
exit /b %ErrorLevel%
