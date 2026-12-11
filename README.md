# QuickDesktop

Utilitário leve para **Windows 11** que substitui o comportamento problemático do `Win + D` sem minimizar suas janelas abertas.

## Como funciona

Em vez de minimizar todas as janelas como o `Win + D` nativo (que perde o estado de restauração assim que você abre um novo aplicativo), o **QuickDesktop** exibe instantaneamente uma janela em tela cheia sobre suas janelas com uma **cópia fiel do seu Desktop**:

- Mesmo papel de parede (com suporte a múltiplos monitores e modos Preencher, Ajustar, Lado a lado, Centralizar, Estender e Expandir).
- Mesmos ícones nas **posições exatas** da sua Área de Trabalho do Windows (incluindo atalhos, pastas, arquivos, Lixeira e Este Computador).
- Barra de tarefas do Windows mantida visível (configurável).
- **Tamanho da janela configurável em porcentagem (40% a 100%)**: em valores menores que 100%, a janela abre centralizada com cantos arredondados e escala proporcionalmente o papel de parede e os ícones.
- **Opção de monitor ativo**: permite abrir a janela apenas no monitor onde o cursor do mouse está no momento (ou em todos os monitores).
- Ao abrir um aplicativo (duplo clique ou `Enter`), a janela do QuickDesktop é ocultada automaticamente e **todas as suas janelas anteriores continuam intactas** logo atrás do novo app.

## Atalhos e Controles

| Ação | Comando |
| --- | --- |
| Abrir / Fechar visualização do Desktop | `Win + D` (configurável) |
| Fechar visualização do Desktop | `Esc` ou clicar na barra de tarefas |
| Abrir aplicativo / atalho | Duplo clique ou `Enter` (ou clique único nas configurações) |
| Abrir app mantendo o Desktop aberto | `Ctrl` + Duplo clique ou `Ctrl + Enter` |
| Navegar entre ícones | Setas do teclado ou digitar as primeiras letras |
| Atualizar ícones e papel de parede | `F5` |
| Menu do ícone / Desktop | Clique com o botão direito |

## Como compilar e executar

```powershell
cd r:\Antigravity\MCPAgent\QuickDesktop
dotnet run -c Release
```

Para publicar automaticamente **todas as 3 versões** em um único comando:

```powershell
dotnet publish -c Release
```

Isso gera:
- `publish\net48\QuickDesktop.exe` (~78 KB, arquivo único para **.NET Framework 4.8** — já incluso no Windows 10/11, sem instalar nada)
- `publish\framework-dependent\QuickDesktop.exe` (~250 KB, arquivo único que requer .NET 9 Desktop Runtime)
- `publish\self-contained\QuickDesktop.exe` (~22,7 MB, arquivo único .NET 9 sem dependência externa)

Também é possível publicar apenas uma delas usando os perfis em `Properties\PublishProfiles\`:

```powershell
dotnet publish -c Release -p:PublishProfile=Net48
dotnet publish -c Release -p:PublishProfile=FrameworkDependent
dotnet publish -c Release -p:PublishProfile=SelfContained
```
