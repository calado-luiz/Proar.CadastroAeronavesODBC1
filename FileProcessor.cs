<Project Sdk="Microsoft.NET.Sdk.Worker">

  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UserSecretsId>dotnet-Proar.CadastroAeronaves.Worker-a1b2c3d4-e5f6-7890-abcd-1234567890ab</UserSecretsId>
    <RootNamespace>Proar.CadastroAeronaves.Worker</RootNamespace>
    <AssemblyName>Proar.CadastroAeronaves.Worker</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Cronos" Version="0.8.4" />
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="8.0.0" />
    <PackageReference Include="Microsoft.Extensions.Hosting.WindowsServices" Version="8.0.0" />
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
    <PackageReference Include="Serilog.Extensions.Hosting" Version="8.0.0" />
    <PackageReference Include="Serilog.Settings.Configuration" Version="8.0.0" />
    <PackageReference Include="Serilog.Sinks.Console" Version="5.0.1" />
    <PackageReference Include="Serilog.Sinks.File" Version="5.0.0" />
    <PackageReference Include="Spectre.Console" Version="0.49.1" />
    <PackageReference Include="System.Data.Odbc" Version="8.0.0" />
    <PackageReference Include="System.Security.Cryptography.ProtectedData" Version="8.0.0" />
  </ItemGroup>

  <!-- Referência ao SAP Business One SDK (DI API).
       A DLL está em lib/SAP na raiz do repositório.
       Mantida disponível para uso futuro (operações sobre objetos SAP). -->
  <ItemGroup>
    <Reference Include="SAPBusinessOneSDK">
      <HintPath>..\lib\SAP\SAPBusinessOneSDK.dll</HintPath>
      <EmbedInteropTypes>False</EmbedInteropTypes>
    </Reference>
  </ItemGroup>

  <!--
    Tratamento especial do appsettings.json.
    Quando o usuário roda o setup, o arquivo em bin/<config>/<tfm>/appsettings.json
    é sobrescrito com as credenciais criptografadas. O comportamento padrão do MSBuild
    é copiar o appsettings.json do projeto a cada build (PreserveNewest), o que sobrescreve
    as credenciais gravadas pelo setup sempre que o arquivo na raiz é "mais novo" (por
    exemplo, após um git pull ou após qualquer edição que mexa no timestamp).

    Solução: removemos o appsettings.json dos itens de Content padrão e adicionamos uma
    cópia controlada que SÓ acontece se o arquivo de destino ainda não existir.
  -->
  <ItemGroup>
    <Content Remove="appsettings.json" />
    <None Include="appsettings.json">
      <CopyToOutputDirectory>Never</CopyToOutputDirectory>
    </None>
  </ItemGroup>

  <Target Name="CopyAppsettingsIfMissing" AfterTargets="Build">
    <Copy
      SourceFiles="appsettings.json"
      DestinationFolder="$(OutDir)"
      Condition="!Exists('$(OutDir)appsettings.json')" />
  </Target>

</Project>
