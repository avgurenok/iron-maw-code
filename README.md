# IRON MAW — source excerpt

Code-only excerpt of a solo-developed Unity 6 co-op horror game (1-4 players, Netcode for GameObjects + Relay, WebGL first, desktop second, URP Forward+, PS1-style 270p look).

Included: C# gameplay/netcode/UI/editor tooling, asmdefs, HLSL shaders, WebGL `.jslib` browser bridges and the WebGL HTML template.
Not included: art, audio, scenes, prefabs, materials, ScriptableObject data and third-party packages, so the project does not open or build from this repo alone.

Layout:
- `Assets/_AlexAvgurenok/Scripts/` — assemblies: API, Core, Boot, GameFlow, Gameplay, UI, Editor
- `Assets/_AlexAvgurenok/Shaders/` — PSX lit, lighting, fullscreen, outline and effect shaders
- `Assets/_AlexAvgurenok/Plugins/WebGL/` — JavaScript interop (`.jslib`)
- `Assets/WebGLTemplates/IronMaw/` — WebGL page template
