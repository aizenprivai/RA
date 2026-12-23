# RA — Roadmap Ambitieuse (v0.4 → v1.0)

> **Vision** : Faire de la **Xbox Series S & Series X** la première station de travail IA locale grand public — un environnement unifié (**Chat · Terminal · IA Locale**) capable de réfléchir, coder, exécuter et accélérer des LLM nativement sur GPU RDNA 2 sans dépendre du cloud.

### Règle de versionnage (stricte)
Chaque nouvelle build/version publiée ou déployée sur Xbox incrémente systématiquement le numéro de version de **`+1`** dans `Package.appxmanifest` et `AssemblyInfo.cs` (ex. `0.4.0.0` → `0.4.1.0` → `0.4.2.0`, et `0.5.0.0` / `0.6.0.0` / `1.0.0.0` pour les jalons majeurs).

### Légende des statuts (honnêteté technique)
`Verified live on Xbox Series S` · `Implemented` · `Prototype` · `Planned` · `Research`

---

## Acquis vérifiés — Fondation `v0.4.0` *(Verified live on Xbox Series S)*
- [x] **Shell 3 piliers Smoked Glass Observatory** (`Chat` · `Terminal` · `IA Locale` + `Paramètres` secondaires), centrage mathématique `* | Auto | *`, arborescence `Projets → Conversations`, menu `+` déroulant vers le bas, visionneuse de code, 4 bannières ASCII RA, toast de statut WCAG.
- [x] **Moteur natif `RA-X 2.2`** (`rax_engine.dll` + `rax_probe.dll`) : Direct3D 12 `FL 11_0` sur `SraKmd_arden`, Shader Model 6.4 **DP4A** (`Q4_0`, `Q5_0`, `Q8_0`, `Q4_K`, `Q6_K`), **100 % GPU offload**, bande passante `DEFAULT` mesurée à **145,2 GB/s**.
- [x] **Benchmarks réels sur Xbox Series S physique (`ctx=2048`)** :
  - `Qwen2.5-0.5B-Instruct (Q4_K_M)` : **41,21** prefill / **34,29** decode tok/s (`390 Mo` GPU, `1 077 Mo` RAM) — **PASS 11/11**.
  - `Qwen2.5-Coder-1.5B-Instruct (Q4_K_M)` : **18,03** prefill / **16,36** decode tok/s (`954 Mo` GPU, `2 303 Mo` RAM) — **PASS 11/11**.
- [x] **Catalogue & téléchargeur HuggingFace GGUF** intégré + présets Series S / Series X + signatures MSIX propres (`CN=XENON-Studio-Dev`).

---

## Phase 1 (`v0.5.x`) — `RA-X 3.0` : Vitesse brute & Modèles 3B–4B sur Series S *(Planned)*
L'objectif est de **doubler l'efficacité réelle sur RDNA 2** et de faire tourner des modèles de classe **3B–4B** confortablement dans l'enveloppe stricte de la Series S (`3 801 Mo` budget GPU / `5 120 Mo` RAM UWP).

- [ ] **Kernels Prefill GEMM par lots (Tiled Matrix-Matrix `cs_6_4`)** : remplacer la boucle GEMV token-par-token en phase prefill par un GEMM tuilé sur mémoire partagée LDS (`groupshared`) pour viser **3× à 5× plus de débit prefill** sur les longs prompts et fichiers de code.
- [ ] **Quantification du KV-Cache (`FP16` → `Q8_0` / `Q4_0`)** : diviser par 2× à 4× l'empreinte mémoire du contexte afin de débloquer **`ctx = 8192` et `16384`** sur Xbox Series S sans OOM.
- [ ] **FlashAttention D3D12 fusionné** : réduire les allers-retours GDDR6 sur l'attention multi-têtes (GQA/MQA) et fusionner `RMSNorm + QKV` et `SiLU + Gate*Up`.
- [ ] **Validation physique Series S des modèles 3B–4B** : `Qwen2.5-Coder-3B-Instruct (Q4_K_M)`, `Llama-3.2-3B-Instruct (Q4_K_M)` et `Phi-3.5-mini-instruct (Q4_K_M)` avec rapport de latence, débit et mémoire réelle.
- [ ] **Prise en charge native des architectures modernes** : Gemma 2/3, DeepSeek-R1-Distill (balises `<think>` affichées dans un bloc de raisonnement repliable dans le Chat), Llama 3.x et Mistral.

---

## Phase 2 (`v0.6.x`) — `RA-X` Autonome : Vrai Agent de Code 100 % Hors-Ligne *(Planned)*
Transformer les trois piliers en une **boucle d'ingénierie autonome** capable d'agir sur tes projets même sans connexion Internet.

- [ ] **Tool-Calling structuré natif (Local & Cloud)** : schéma d'outils unifié (`read_file`, `write_file`, `apply_patch`, `search_code`, `run_terminal`, `list_project`) utilisable directement par `Qwen2.5-Coder-1.5B/3B` en local via décodage contraint (GBNF / JSON grammar).
- [ ] **Boucle Agentique multi-étapes visible** : planification → édition → exécution terminal → lecture d'erreur → correction automatique, pilotée par les **carrés pulsants d'agents** en bas à droite et respectant strictement la posture `Demander` / `Toujours autoriser`.
- [ ] **Diff interactif par bloc (Hunk-by-Hunk)** : accepter ou rejeter chaque modification proposée par l'IA à la manette (`LB`/`RB` pour naviguer les hunks, `A` accepter, `X` rejeter) avec checkpoint SHA-256 automatique avant toute écriture.
- [ ] **Indexation sémantique locale du projet (RAG léger en Rust)** : recherche instantanée dans les fichiers du workspace (`xenon_core`) pour injecter automatiquement les extraits pertinents sans saturer la fenêtre de contexte.

---

## Phase 3 (`v0.7.x`) — `RA-X 4.0` : Streaming de Poids NVMe, MoE & Puissance Xbox Series X *(Research / Planned)*
Exploiter l'architecture matérielle unique des consoles Xbox (**SSD NVMe rapide + UMA GDDR6**) pour dépasser la limite apparente de la RAM.

- [ ] **Profil matériel Xbox Series X** : détection automatique de l'enveloppe mémoire supérieure et des 52 CU RDNA 2 (~560 GB/s) pour débloquer les modèles **7B–14B (`Q4_K_M`)** en 100 % GPU offload (`Qwen2.5-Coder-7B`, `DeepSeek-R1-Distill-Qwen-7B`, `Qwen2.5-14B Q3_K_M`).
- [ ] **Support Mixture-of-Experts (MoE) sur Xbox** : chargement résident des couches partagées + routeur sur GPU, et chargement dynamique / streaming des experts actifs depuis le SSD NVMe ou la RAM CPU (ex. `Qwen3-MoE`, `OLMoE`, `Mixtral` quantifiés).
- [ ] **Pipeline de streaming asynchrone SSD → GPU (`DirectStorage`-like / `async I/O` UWP)** : permettre d'exécuter des modèles dépassant le budget GPU UWP de 3,8 Go sur Series S avec chevauchement calcul/transfert.
- [ ] **Speculative Decoding (Draft 0.5B + Target 3B/7B)** : utiliser `Qwen2.5-0.5B` (34+ tok/s) comme modèle brouillon pour accélérer de **1,6× à 2,2×** la génération d'un modèle cible 3B ou 7B sur la même console.

---

## Phase 4 (`v0.8.x`) — Hybrid Mesh (Local + Cloud) & Écosystème Développeur *(Planned)*
Combiner la souveraineté du local avec la puissance du cloud et de GitHub quand la console est connectée.

- [ ] **Routage hybride intelligent (Auto-Router)** : tâches rapides, complétion, résumés et confidentialité en **100 % local RA-X** ; escalade transparente en 1 clic vers **Gemini / API OpenAI-compatible (Ollama LAN, LM Studio, OpenRouter, Anthropic)** pour les tâches géantes.
- [ ] **Serveur API local compatible OpenAI sur LAN** *(sous réserve des capacités réseau UWP)* : exposer RA-X sur le réseau local pour utiliser ta Xbox Series S/X comme serveur d'inférence IA depuis ton PC ou ton téléphone.
- [ ] **Intégration GitHub complète dans le flux Chat/Terminal** : création de branches, commits atomiques, ouverture de PR, suivi en direct des builds GitHub Actions et téléchargement des artefacts directement depuis RA.
- [ ] **Gestionnaire de téléchargements HuggingFace robuste** : pause/reprise, vérification SHA-256 automatique, estimation temps réel de compatibilité VRAM/RAM avant téléchargement, import depuis clé USB (`removableStorage`).

---

## Phase 5 (`v0.9.x` → `v1.0.0`) — Expérience Salon Ultime, Voix & Release Publique *(Planned)*
Polir chaque détail pour que RA ressemble à un produit commercial de référence sur télévision.

- [ ] **Dictée vocale manette / micro-casque Xbox** : parler directement à RA depuis le canapé (`Hold RB` ou raccourci dédié) pour dicter des prompts et des commandes terminal sans clavier physique.
- [ ] **Suite de benchmarks ouverte RA-X (`ra-bench`)** : export JSON/Markdown standardisé (Series S vs Series X, CPU vs GPU, DP4A vs FP16, prefill/decode/TTFT/RAM) publiable directement sur GitHub.
- [ ] **Mode Hors-Ligne intégral vérifié** : démarrage, chargement modèle, chat, édition de projet, checkpoints et terminal 100 % fonctionnels sans aucun accès réseau.
- [ ] **Build Release `x64` `.NET Native` durci** : profilage mémoire longue durée (sessions > 2 h sans fuite), stabilité frame-pacing 60 Hz sur TV 4K/1080p, documentation complète et paquet **`RA v1.0.0.0`**.
