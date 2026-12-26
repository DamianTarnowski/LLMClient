// One set of storage models for the native app and the portable tests.
// Public names at existing call sites stay short. The SQLite table names stay unchanged.
global using AiModel = LLMClient.Core.Models.AiModel;
global using AiProvider = LLMClient.Core.Models.AiProvider;
global using ApiProviderInfo = LLMClient.Core.Models.ApiProviderInfo;
global using ApiProviders = LLMClient.Core.Models.ApiProviders;
global using Conversation = LLMClient.Core.Models.Conversation;
global using Memory = LLMClient.Core.Models.Memory;
global using Message = LLMClient.Core.Models.Message;
global using RagChunk = LLMClient.Core.Models.RagChunk;
global using RagDocument = LLMClient.Core.Models.RagDocument;
