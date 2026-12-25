# Terrarium 3D

Mod de [tModLoader](https://store.steampowered.com/app/1281930/tModLoader/) que transforma o teu mundo de Terraria em 3D, com câmera em primeira pessoa, terceira pessoa ou diorama. O mapa 2D ganha 96 blocos de profundidade, e a fatia do meio continua sendo o mundo normal.

Ainda está em desenvolvimento, então espera uns bugs. Faz backup do teu mundo antes, ou testa num mundo novo.

## Como instalar

1. Instala o Terraria e o tModLoader pela Steam (o tModLoader é grátis pra quem tem o Terraria).
2. Baixa o `Terrarium3D.tmod` em [Releases](https://github.com/Mirtraxxx/Terrarium3D/releases/latest).
3. Coloca o arquivo em `Documentos\My Games\Terraria\tModLoader\Mods` (cria a pasta `Mods` se ela não existir).
4. Abre o tModLoader, vai em **Workshop > Gerenciar Mods**, ativa o **Terrarium 3D** e recarrega os mods.
5. Entra num mundo no modo **um jogador** e aperta **V**.

O arquivo foi compilado no tModLoader 2026.10.3.1. Se não carregar, atualiza o tModLoader.

## Controles

| Tecla | O que faz |
|---|---|
| V | Liga e desliga o 3D |
| K | Troca a câmera (L se o Cheat Sheet estiver instalado) |
| WASD, Espaço | Correr e pular |
| Shift (segurar) | Pega sozinho a ferramenta certa pro que está na mira |
| X ou dois toques em WASD | Dash |
| Botão esquerdo / direito | Minerar e atacar / colocar |
| C | Descer de plataforma |
| F | Colocar tocha, de qualquer tipo |
| G | Voltar pra camada do meio |
| R | Montaria e carrinho |
| Ctrl | Smart Cursor: abre túnel, constrói além da beirada e espaça as tochas |

## Compilar

Clona o repositório em `Documentos\My Games\Terraria\tModLoader\ModSources\Terrarium3D` e compila pelo próprio tModLoader, em **Workshop > Desenvolver Mods**. Os testes estão explicados em [tests/README.md](tests/README.md).
