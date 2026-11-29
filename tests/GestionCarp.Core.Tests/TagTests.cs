using GestionCarp.Core.Search;
using GestionCarp.Core.Tags;

namespace GestionCarp.Core.Tests;

public class TagTests
{
    [Fact]
    public void TagsAreToggledRenamedFollowMovesAndAreSearchable()
    {
        using var t = new TempFolder();
        using var store = new TempFolder();
        var a = t.File("Proyecto/plano.pdf");
        var b = t.File("Proyecto/notas.txt");
        var folder = t.Combine("Proyecto");
        string file = Path.Combine(store.Path, "tags.json");
        var tags = new TagStore(file);

        tags.Toggle(new[] { a, b }, "red");
        tags.Toggle(new[] { folder }, "blue");
        Assert.Equal(new[] { "red" }, tags.Get(a));
        tags.Toggle(new[] { a, b }, "red");                              // todos la tenían: se quita
        Assert.Empty(tags.Get(a));
        tags.Toggle(new[] { a }, "red");
        tags.Toggle(new[] { a }, "green");
        Assert.Equal(new[] { "red", "green" }, tags.Get(a));             // en el orden de los colores

        tags.Rename("red", "Importante");
        var index = FileIndex.Build(new[] { t.Path });
        string[] Find(string q) => index.Search(SearchQuery.Parse(q, providers: new SearchProviders { Tags = tags }))
            .Select(id => index.Get(id).Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "plano.pdf" }, Find("tag:importante"));
        Assert.Equal(new[] { "plano.pdf" }, Find("tag:rojo"));           // también por el color
        Assert.Equal(new[] { "Proyecto" }, Find("etiqueta:azul"));
        Assert.Equal(new[] { "Proyecto", "plano.pdf" }, Find("tag:"));   // cualquier etiqueta

        // Se guardan y siguen al archivo (y a lo que hay dentro de una carpeta) al moverlo.
        var reopened = new TagStore(file);
        Assert.Equal("Importante", reopened.Definition("red")!.DisplayName);
        reopened.Move(folder, t.Combine("Obra"));
        Assert.Equal(new[] { "red", "green" }, reopened.Get(t.Combine("Obra/plano.pdf")));
        Assert.Equal(new[] { "blue" }, reopened.Get(t.Combine("Obra")));
        Assert.Empty(reopened.Get(a));
        Assert.Equal(2, reopened.Prune(_ => false));
    }
}
