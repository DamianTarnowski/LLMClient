using LLMClient.Core.Models;
using LLMClient.Core.Persistence;
using LLMClient.Services.LocalSearch;

internal static class IndexCheck
{
    internal static async Task RunAsync(EncoderFiles model, string[] texts, List<float[]> stored,
        List<float[]> queries, string temporaryKey)
    {
        SQLitePCL.Batteries_V2.Init();
        var folder = Directory.CreateTempSubdirectory("llmclient-encoder-");
        try
        {
            await using var database = new LocalDatabase(Path.Combine(folder.FullName, "index.db3"),
                _ => Task.FromResult<string?>(temporaryKey), db =>
                {
                    ConversationArchive.Migrate(db);
                    db.CreateTable<RagDocument>();
                    db.CreateTable<RagChunk>();
                });
            var archive = new ConversationArchive(database);
            using var access = await database.AcquireAsync();
            var db = access.Connection;
            var thread = new Conversation { Title = "Demo", CreatedAt = DateTime.UtcNow };
            await db.InsertAsync(thread);

            // Repeat real, encoded notes beyond the previous 500-row cutoff.
            // One legacy row with an otherwise perfect match must not be used.
            await db.RunInTransactionAsync(connection =>
            {
                for (int i = 0; i < 515; i++)
                {
                    var k = i == 0 ? 0 : 1 + i % 2;
                    connection.Insert(new Message
                    {
                        ConversationId = thread.Id, Timestamp = thread.CreatedAt.AddSeconds(i),
                        IsUser = true, Content = texts[k],
                        Embedding = Bytes(stored[k]), EmbeddingVersion = model.IndexVersion
                    });
                }
                connection.Insert(new Message
                {
                    ConversationId = thread.Id, Timestamp = thread.CreatedAt.AddSeconds(520),
                    IsUser = true, Content = texts[0], Embedding = Bytes(queries[0]), EmbeddingVersion = model.Id
                });
            });

            var counts = await archive.ReadStatusAsync(model.IndexVersion);
            if (counts is not { Current: 515, Outdated: 1, Missing: 0 })
                throw new InvalidDataException("Stale records counted as current.");
            for (int i = 0; i < texts.Length; i++)
            {
                var query = new VectorQuery(model.IndexVersion, queries[i]);
                var ranked = await archive.SearchVectorsAsync(query, 0, 1);
                var hybrid = await archive.SearchHybridAsync(texts[i], query, .7f, 0, 1);
                if (ranked.Single().message.Content != texts[i] || hybrid.Single().message.Content != texts[i] ||
                    (i == 0 && ranked.Single().message.Id != 1))
                    throw new InvalidDataException("The selected encoder did not find the expected record.");
                var doc = await DocumentLibrary.ImportAsync(db, $"note-{i}.txt", texts[i]);
                var chunk = await db.Table<RagChunk>().Where(c => c.DocumentId == doc.Id).FirstAsync();
                chunk.EncoderVersion = model.IndexVersion;
                chunk.Embedding = Bytes(stored[i]);
                if (!await DocumentLibrary.WriteVectorAsync(db, chunk))
                    throw new InvalidDataException("The document index rejected its current source.");
            }

            var chunks = await db.Table<RagChunk>().ToListAsync();
            var search = new PassageRanking("rower", new VectorQuery(model.IndexVersion, queries[0]), 0, .7f);
            var first = chunks.Select(search.Match).OfType<PassageMatch>().MaxBy(m => m.Score);
            if (first?.Source.Content != texts[0] || first.Terms.Length != 1 ||
                await DocumentLibrary.CountPendingAsync(db, model.IndexVersion) != 0 ||
                await DocumentLibrary.CountPendingAsync(db, model.Id) != 3 ||
                (await DocumentLibrary.ReadAsync(db, false, model.IndexVersion)).Any(r => r.IndexedChunkCount != 1))
                throw new InvalidDataException("Document ranking or coverage does not match the model version.");
            var pure = new PassageRanking("rower", new VectorQuery(model.IndexVersion, queries[0]), 0, 1);
            var bike = pure.Match(first.Source);
            if (bike is null || bike.Terms.Length != 1 || bike.TextScore != 1 || bike.Score != bike.VectorScore)
                throw new InvalidDataException("A vector hit lost its word trace or changed its score.");
            var otherVersion = new PassageRanking("rower", new VectorQuery(model.Id, queries[0]), 0, 1);
            if (otherVersion.Match(first.Source) is not null)
                throw new InvalidDataException("A literal match was admitted in vector mode with an old encoder.");
            var unseen = new PassageRanking("telescope", new VectorQuery(model.IndexVersion, queries[0]), 0, 1);
            if (unseen.Match(first.Source) is not { Terms.Length: 0, TextScore: 0 } semantic ||
                semantic.Score != bike.Score ||
                pure.Match(new RagChunk { Content = first.Source.Content, Embedding = first.Source.Embedding }) is not null)
                throw new InvalidDataException("A lexical trace affected pure vector retrieval.");
            Console.WriteLine("Verified 516 messages, three document vectors, older records and both rankings.");
        }
        finally
        {
            if (folder.Exists && folder.LinkTarget is null &&
                folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                folder.Name.StartsWith("llmclient-encoder-", StringComparison.Ordinal))
                folder.Delete(recursive: true);
        }
    }

    private static byte[] Bytes(float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
