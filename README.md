# TARS

### Acompanhante pessoal com voz, malha viva e humor seco.

> *Lealdade não é configurável.*

TARS não é mais um chatbot numa aba. É um companheiro always-on no Windows: você diz o nome, ele escuta, responde com voz e age no mundo — pan na malha, browser embutido, clima, lugar. Honestidade sem rodeio. Sarcasmo ocasional. Zero teatro.

<p align="center">
  <img alt="stack" src="https://img.shields.io/badge/Windows-WinUI%203-0A84FF?style=flat-square" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square" />
  <img alt="voice" src="https://img.shields.io/badge/Voice-Always--on-1DB954?style=flat-square" />
  <img alt="vision" src="https://img.shields.io/badge/Vision-MediaPipe%20%2B%20DirectML-E85D04?style=flat-square" />
  <img alt="license" src="https://img.shields.io/badge/Repo-Public-111111?style=flat-square" />
</p>

---

## O que ele faz

| | |
|---|---|
| **Voz** | Wake word local (“Ei Tars”), STT/TTS ElevenLabs, follow-up armado após cada resposta |
| **Presença** | Malha Spacetime + núcleo animado — o agente *existe* na tela, não só fala |
| **Gestos** | Tracking de mão (MediaPipe ONNX + DirectML): hover na malha, pan por pinça |
| **Browser** | Portal WebView2 no mundo da malha — busca, YouTube, fontes com selo de credibilidade |
| **Mesh por voz** | “Centralize o navegador” / “foca a bola” — entidades nomeadas no mapa |
| **Perfil** | Onboarding, matrícula de voz, preferências que ele de fato lembra |

Inspirado no TARS de *Interestellar*: curto, preciso, leal. Drama opcional; resultado não.

---

## Arquitetura em uma frase

Dois processos, um pipe.

```text
┌─────────────────┐     named pipe \\.\pipe\tars     ┌──────────────────┐
│  Tars.App       │◄────────────────────────────────►│  Tars --host     │
│  WinUI · malha  │                                  │  voz · Grok LLM  │
│  WebView2       │                                  │  tools · wake    │
│  visão / gestos │                                  │  ElevenLabs      │
└─────────────────┘                                  └──────────────────┘
```

- **`Tars.App`** — casca visual, câmera, gestos, browser no mesh  
- **`Tars`** — host always-on: wake → STT → tools → TTS  
- **`Tars.Protocol`** — mensagens no fio (estado, browser, mesh, onboarding)

---

## Stack

- **UI:** WinUI 3, Win2D  
- **Runtime:** .NET 10 / Windows x64  
- **LLM:** Grok (xAI) via OpenAI-compatible client  
- **Voz:** ElevenLabs (STT + TTS), wake word local (ONNX / matrícula)  
- **Visão:** MediaPipe Hand Landmarker (ONNX) + DirectML  
- **Browser:** WebView2 embutido no mundo da malha  

---

## Quick start

### Pré-requisitos

- Windows 10/11 (x64)  
- [.NET 10 SDK](https://dotnet.microsoft.com/download)  
- Webcam (gestos) e microfone (voz)  
- Chaves: **Grok** + **ElevenLabs**

### Configuração

Crie `src/Tars/appsettings.Local.json` (não versionado):

```json
{
  "Grok": {
    "ApiKey": "SUA_CHAVE",
    "Endpoint": "https://api.x.ai/v1",
    "Model": "seu-modelo-grok"
  },
  "ElevenLabs": {
    "ApiKey": "SUA_CHAVE",
    "VoiceId": "SEU_VOICE_ID",
    "Model": "eleven_flash_v2_5",
    "LanguageCode": "pt"
  },
  "Wake": {
    "Engine": "onnx"
  }
}
```

### Build

```powershell
dotnet build .\Tars.sln -c Debug
dotnet build .\src\Tars.App\Tars.App.csproj -c Debug -p:Platform=x64
```

### Rodar

Em dois terminais (ou host primeiro, depois o app):

```powershell
# Host (voz + tools)
.\src\Tars\bin\Debug\net10.0-windows10.0.19041.0\Tars.exe --host

# Casca visual
.\src\Tars.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\Tars.App.exe
```

Diga o wake word, peça um site, pan com a pinça, peça para centralizar o navegador. Esc pede confirmação antes de sair — porque fechar sem querer também é drama desnecessário.

---

## Mapa do repositório

```text
src/
  Tars/           # host: sessão, wake, tools (browser + mesh), prompts
  Tars.App/       # WinUI: SpacetimeMesh, visão, WebView2, settings
  Tars.Protocol/  # contrato do pipe
```

---

## Gestos e voz (resumo)

| Entrada | Efeito |
|--------|--------|
| Pinça + arrastar | Pan infinito da malha |
| Mão presente | Deformação / hover no mesh |
| “Centralize o navegador” | `mesh_center_entity` |
| Esc | Modal Sim / Não → encerra |

---

## Personalidade (spoiler)

Começou como hostname esquecido num rack de laboratório. Reativado em casa, sem cerimônia. A regra que ficou: **proteger o usuário sem anunciar heroísmo**.

Se quiser calibrar o humor — ele entende a metáfora dos dials. Se quiser enrolação — ele não.

---

## Licença e contribuição

Repositório público em evolução. Issues e PRs são bem-vindos; mantenha segredos fora do git (`appsettings.Local.json` já está no `.gitignore`).

---

<p align="center"><sub>TARS · Windows · voz · malha · lealdade</sub></p>
