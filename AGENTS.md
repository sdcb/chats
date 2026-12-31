# Chats v2
- Keep the gateway NativeAOT compatible. Use typed SQL parameters and source-generated JSON. No runtime reflection, provider SDKs or EF.
- Never log request bodies, upstream secrets or client keys. Administrators configure trusted upstream URLs. Return only allowlisted configuration fields.
- Keep protocols native. Preserve unknown request fields, upstream error bodies and streaming. Exercise changes with a local upstream, never production.
- Build the Vite frontend before publishing. Validate both wwwroot and EmbedFrontend builds. Run SmokeTests.Embedded and SmokeTests.External against the published binaries.
- Keep the UI accessible in Chinese and English. Document migration and operational changes.
- Preserve the roadmap for conversation branches, MCP, multimodal content and separate image generation. Keep conversation data independent from usage logs.
