# ClamAV Sentinel

Antivirus libre de escritorio para **Windows y macOS** con el motor de [ClamAV](https://www.clamav.net/), hecho con
[Avalonia UI](https://avaloniaui.net/) y .NET 10. Sucesor multiplataforma de
[ClamAV GUI](https://github.com/tonyreeldev/clamav-gui). Linux llegará en una etapa futura.

> **En desarrollo.** Ver `docs/specs` (diseño) y `docs/plans` (plan por etapas).

ClamAV® es una marca registrada de Cisco Systems, Inc. ClamAV Sentinel es un proyecto independiente y **no** es un
producto oficial de Cisco ni del proyecto ClamAV.

## Compilar

```
dotnet build ClamAVSentinel.slnx
dotnet test ClamAVSentinel.slnx
dotnet run --project src/ClamAVSentinel.App
```

## Licencia

GPL-3.0-or-later. Ver [LICENSE](LICENSE).
