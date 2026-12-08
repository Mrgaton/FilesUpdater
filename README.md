# FilesUpdater

Empecé FilesUpdater con un objetivo: reducir al máximo el tiempo que se tarda en descargar, actualizar o reparar un juego. El proyecto incluye una herramienta para preparar los archivos y un cliente que sincroniza la instalación desde un servidor HTTP o una CDN.

## Cómo funciona

`FilesCompiler` genera un manifiesto (`snapshot.upack`) y comprime cada archivo con Zstandard. Los archivos grandes se dividen en bloques fijos de 99,5 MiB. `FilesUpdater` usa el manifiesto y XXH3 para comprobar qué archivos puede conservar. Si falta un archivo o ha cambiado, lo descarga entero. Los bloques permiten descargar partes de un archivo grande en paralelo y reanudar la descarga tras una interrupción.

El proyecto está escrito en C# para .NET 11 (preview) y usa Photino.NET para la interfaz de escritorio en Windows y Linux. El cliente puede verificar la firma ECDSA del manifiesto con una clave pública integrada.

## Uso

El flujo de la versión de bloques fijos se ejecuta desde la raíz del repositorio. Para compilar se necesita el SDK de .NET 11 y tres archivos de la carpeta externa `CSharp Shared` (`AnsiHelper.cs`, `IniReader.cs` y `Crc32CAlgorithm.cs`).

1. Edita [`FilesUpdater/updater.config.json`](FilesUpdater/updater.config.json). Define `endpoint` con la URL base de los paquetes, `installPath` con una carpeta dedicada al juego y `proyectName` con un identificador. El cliente elimina archivos que sobran en la carpeta gestionada. Añade partidas y otros datos locales a `excludedFiles` o `excludedDirectories`.
2. Empaqueta el juego y sube el contenido de `paquetes/` a `endpoint`, conservando las rutas.

   ```sh
   dotnet run -c Release --project FilesCompiler -- compile FilesUpdater/updater.config.json ./juego ./paquetes
   ```

3. Usa el `ecdsa_key.der` generado al empaquetar como clave pública en la raíz del proyecto y guarda `ecdsa.key` en privado para firmar las próximas versiones. Compila y ejecuta el cliente con esa configuración integrada.

   ```sh
   dotnet run -c Release --project FilesUpdater
   ```

## Próximos cambios

La migración a bloques definidos por contenido (CDC) busca reutilizar partes de un archivo entre versiones y descargar solo lo que cambió. El diseño está en [`ideas/`](ideas/).

## Licencia

[GPL-3.0](LICENSE.md).
