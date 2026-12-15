# <img src="docs/icone.png" width="40" align="top"> Achei

Busca de arquivos rápida e leve para **Windows 10/11**, com um ícone flutuante preto fosco
e visual no tema **Omarchy Matte Black**.

![Janela de busca](docs/janela.png)

## Como usar

- **Passe o mouse no ícone flutuante** (ou aperte **Ctrl+Alt+Espaço**) e digite parte do nome.
- **Clique fora** da janela (ou aperte **Esc**) para fechar.
- Selecione o texto da busca com o mouse (arrastar, duplo clique) ou **Shift+setas**; **Ctrl+C/X/V** copiam, recortam e colam.
- **Enter** abre o arquivo · **Ctrl+Enter** mostra na pasta · **Tab** troca o filtro.
- **Arraste** um resultado direto para o WhatsApp, e-mail ou outra pasta.
- Botão direito no ícone flutuante: onde procurar (PC inteiro ou uma pasta), iniciar com o Windows, etc.

![Ícone flutuante: normal, mouse em cima e indexando](docs/bolinha.png)

## O que ele faz bem

- Acha **sem acento e fora de ordem** (`joao apolice` acha *Apólice - João Silva.pdf*).
- Tolera **erro de digitação** (`aplice` acha *Apólice*).
- Coloca no topo o que você **abre com frequência** e o que foi **modificado recentemente**.
- Filtros: documentos, PDF, planilhas, imagens, pastas — ou digite `.pdf`.
- Mostra os **ícones reais** dos arquivos (os mesmos do Explorer).
- Índice compacto em memória, atualizado em segundo plano com prioridade baixa;
  arquivos novos aparecem na hora (vigia de pastas).
- Um único `Achei.exe` (~340 KB), sem instalar nada extra (.NET Framework 4.8 já vem no Windows).

## Instalar

Baixe a versão mais recente em **[Releases](https://github.com/jean00-bit/achei/releases/latest)** (arquivo `Achei-…-instalador.zip` em *Assets*), extraia e rode
`AcheiSetup.exe`. Não precisa de administrador. Se o Windows avisar "O Windows protegeu o computador",
clique em **Mais informações → Executar assim mesmo** (o instalador não tem assinatura digital paga).

Para remover: Configurações → Aplicativos → Achei.

## Estrutura do código

| Pasta | Conteúdo |
|---|---|
| `src/Engine` | índice, varredura de pastas, ranking, busca tolerante a erro, vigia de mudanças |
| `src/UI` | ícone flutuante, janela de busca, menus, ícones, tema |
| `src/App` | início do programa, preferências, serviço do índice |
| `res/` | ícone, manifesto (alta resolução), `Achei.exe.config` |
| `installer.nsi` | instalador (NSIS) |
| `test/` | testes do motor e gerador de prévias |

Veja `LEIAME.txt` para compilar.

## Dados no seu computador

- `%LOCALAPPDATA%\Programs\Achei` — o programa
- `%LOCALAPPDATA%\Achei` — índice, histórico, preferências e `erros.log`
