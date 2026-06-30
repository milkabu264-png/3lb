// =============================================================================
// Library API — single-file ASP.NET Core minimal API
//
// Entities / relationships:
//   Author (1) ----------< Book (many)   -> one-to-many
//   Book   (many) >---< Genre (many)     -> many-to-many (via join table BookGenre)
//
// Run with:
//   dotnet restore
//   dotnet run
// Then browse to http://localhost:5000/swagger (if Swagger pkg added) or just
// hit the endpoints listed below with curl / Postman.
// =============================================================================

using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Reflection.Emit;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<LibraryContext>(opt =>
    opt.UseSqlite("Data Source=library.db"));

var app = builder.Build();

// Ensure database/schema exists on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LibraryContext>();
    db.Database.EnsureCreated();
}

// =============================================================================
// AUTHORS  (CRUD)
// =============================================================================
app.MapGet("/authors", async (LibraryContext db) =>
    await db.Authors.ToListAsync());

app.MapGet("/authors/{id:int}", async (int id, LibraryContext db) =>
    await db.Authors.Include(a => a.Books)
                     .FirstOrDefaultAsync(a => a.Id == id)
        is Author author ? Results.Ok(author) : Results.NotFound());

app.MapPost("/authors", async (Author input, LibraryContext db) =>
{
    var author = new Author { Name = input.Name, Bio = input.Bio };
    db.Authors.Add(author);
    await db.SaveChangesAsync();
    return Results.Created($"/authors/{author.Id}", author);
});

app.MapPut("/authors/{id:int}", async (int id, Author input, LibraryContext db) =>
{
    var author = await db.Authors.FindAsync(id);
    if (author is null) return Results.NotFound();

    author.Name = input.Name;
    author.Bio = input.Bio;
    await db.SaveChangesAsync();
    return Results.Ok(author);
});

app.MapDelete("/authors/{id:int}", async (int id, LibraryContext db) =>
{
    var author = await db.Authors.FindAsync(id);
    if (author is null) return Results.NotFound();

    db.Authors.Remove(author); // cascades to Books
    await db.SaveChangesAsync();
    return Results.NoContent();
});

// =============================================================================
// GENRES  (CRUD)
// =============================================================================
app.MapGet("/genres", async (LibraryContext db) =>
    await db.Genres.ToListAsync());

app.MapGet("/genres/{id:int}", async (int id, LibraryContext db) =>
    await db.Genres.FindAsync(id) is Genre genre ? Results.Ok(genre) : Results.NotFound());

app.MapPost("/genres", async (Genre input, LibraryContext db) =>
{
    var genre = new Genre { Name = input.Name };
    db.Genres.Add(genre);
    await db.SaveChangesAsync();
    return Results.Created($"/genres/{genre.Id}", genre);
});

app.MapPut("/genres/{id:int}", async (int id, Genre input, LibraryContext db) =>
{
    var genre = await db.Genres.FindAsync(id);
    if (genre is null) return Results.NotFound();

    genre.Name = input.Name;
    await db.SaveChangesAsync();
    return Results.Ok(genre);
});

app.MapDelete("/genres/{id:int}", async (int id, LibraryContext db) =>
{
    var genre = await db.Genres.FindAsync(id);
    if (genre is null) return Results.NotFound();

    db.Genres.Remove(genre); // cascades to BookGenre rows
    await db.SaveChangesAsync();
    return Results.NoContent();
});

// =============================================================================
// BOOKS  (CRUD) — belongs to one Author, can have many Genres
// =============================================================================
app.MapGet("/books", async (LibraryContext db) =>
    await db.Books
             .Include(b => b.Author)
             .Include(b => b.BookGenres).ThenInclude(bg => bg.Genre)
             .Select(b => new BookDto(
                 b.Id, b.Title, b.Year, b.AuthorId, b.Author!.Name,
                 b.BookGenres.Select(bg => bg.Genre!.Name).ToList()))
             .ToListAsync());

app.MapGet("/books/{id:int}", async (int id, LibraryContext db) =>
{
    var b = await db.Books
                     .Include(x => x.Author)
                     .Include(x => x.BookGenres).ThenInclude(bg => bg.Genre)
                     .FirstOrDefaultAsync(x => x.Id == id);
    if (b is null) return Results.NotFound();

    return Results.Ok(new BookDto(
        b.Id, b.Title, b.Year, b.AuthorId, b.Author!.Name,
        b.BookGenres.Select(bg => bg.Genre!.Name).ToList()));
});

// Create a book. Body: { title, year, authorId, genreIds: [1,2,3] }
app.MapPost("/books", async (BookCreateDto input, LibraryContext db) =>
{
    var author = await db.Authors.FindAsync(input.AuthorId);
    if (author is null) return Results.BadRequest($"Author {input.AuthorId} does not exist.");

    var book = new Book { Title = input.Title, Year = input.Year, AuthorId = input.AuthorId };

    if (input.GenreIds is not null)
    {
        var genres = await db.Genres.Where(g => input.GenreIds.Contains(g.Id)).ToListAsync();
        foreach (var g in genres)
            book.BookGenres.Add(new BookGenre { Genre = g });
    }

    db.Books.Add(book);
    await db.SaveChangesAsync();
    return Results.Created($"/books/{book.Id}", book);
});

// Update a book's own fields, author, and full genre set
app.MapPut("/books/{id:int}", async (int id, BookCreateDto input, LibraryContext db) =>
{
    var book = await db.Books.Include(b => b.BookGenres).FirstOrDefaultAsync(b => b.Id == id);
    if (book is null) return Results.NotFound();

    var author = await db.Authors.FindAsync(input.AuthorId);
    if (author is null) return Results.BadRequest($"Author {input.AuthorId} does not exist.");

    book.Title = input.Title;
    book.Year = input.Year;
    book.AuthorId = input.AuthorId;

    // Replace the many-to-many genre set
    book.BookGenres.Clear();
    if (input.GenreIds is not null)
    {
        var genres = await db.Genres.Where(g => input.GenreIds.Contains(g.Id)).ToListAsync();
        foreach (var g in genres)
            book.BookGenres.Add(new BookGenre { Genre = g });
    }

    await db.SaveChangesAsync();
    return Results.Ok(book);
});

app.MapDelete("/books/{id:int}", async (int id, LibraryContext db) =>
{
    var book = await db.Books.FindAsync(id);
    if (book is null) return Results.NotFound();

    db.Books.Remove(book); // cascades to BookGenre rows
    await db.SaveChangesAsync();
    return Results.NoContent();
});

// =============================================================================
// BOOK_GENRES — direct CRUD on the many-to-many join table itself
// (lets you attach/detach a single genre to/from a book without resending
//  the whole book payload)
// =============================================================================
app.MapGet("/books/{bookId:int}/genres", async (int bookId, LibraryContext db) =>
    await db.BookGenres.Where(bg => bg.BookId == bookId)
                        .Include(bg => bg.Genre)
                        .Select(bg => bg.Genre)
                        .ToListAsync());

app.MapPost("/books/{bookId:int}/genres/{genreId:int}", async (int bookId, int genreId, LibraryContext db) =>
{
    if (!await db.Books.AnyAsync(b => b.Id == bookId)) return Results.NotFound("Book not found.");
    if (!await db.Genres.AnyAsync(g => g.Id == genreId)) return Results.NotFound("Genre not found.");

    var exists = await db.BookGenres.AnyAsync(bg => bg.BookId == bookId && bg.GenreId == genreId);
    if (exists) return Results.Conflict("Link already exists.");

    db.BookGenres.Add(new BookGenre { BookId = bookId, GenreId = genreId });
    await db.SaveChangesAsync();
    return Results.Created($"/books/{bookId}/genres/{genreId}", null);
});

app.MapDelete("/books/{bookId:int}/genres/{genreId:int}", async (int bookId, int genreId, LibraryContext db) =>
{
    var link = await db.BookGenres.FirstOrDefaultAsync(bg => bg.BookId == bookId && bg.GenreId == genreId);
    if (link is null) return Results.NotFound();

    db.BookGenres.Remove(link);
    await db.SaveChangesAsync();
    return Results.NoContent();
});

app.Run();

// =============================================================================
// ENTITIES
// =============================================================================
class Author
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Bio { get; set; }
    public List<Book> Books { get; set; } = new();
}

class Genre
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<BookGenre> BookGenres { get; set; } = new();
}

class Book
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int? Year { get; set; }

    public int AuthorId { get; set; }     // FK -> one-to-many side
    public Author? Author { get; set; }

    public List<BookGenre> BookGenres { get; set; } = new();
}

// Join entity for the many-to-many Book <-> Genre relationship
class BookGenre
{
    public int BookId { get; set; }
    public Book? Book { get; set; }

    public int GenreId { get; set; }
    public Genre? Genre { get; set; }
}

// DTOs used for request/response shaping
record BookCreateDto(string Title, int? Year, int AuthorId, List<int>? GenreIds);
record BookDto(int Id, string Title, int? Year, int AuthorId, string AuthorName, List<string> Genres);

// =============================================================================
// DB CONTEXT
// =============================================================================
class LibraryContext : DbContext
{
    public LibraryContext(DbContextOptions<LibraryContext> options) : base(options) { }

    public DbSet<Author> Authors => Set<Author>();
    public DbSet<Genre> Genres => Set<Genre>();
    public DbSet<Book> Books => Set<Book>();
    public DbSet<BookGenre> BookGenres => Set<BookGenre>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Author 1 ---- N Book
        modelBuilder.Entity<Book>()
            .HasOne(b => b.Author)
            .WithMany(a => a.Books)
            .HasForeignKey(b => b.AuthorId)
            .OnDelete(DeleteBehavior.Cascade);

        // Book N ---- N Genre via BookGenre
        modelBuilder.Entity<BookGenre>()
            .HasKey(bg => new { bg.BookId, bg.GenreId });

        modelBuilder.Entity<BookGenre>()
            .HasOne(bg => bg.Book)
            .WithMany(b => b.BookGenres)
            .HasForeignKey(bg => bg.BookId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<BookGenre>()
            .HasOne(bg => bg.Genre)
            .WithMany(g => g.BookGenres)
            .HasForeignKey(bg => bg.GenreId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Genre>()
            .HasIndex(g => g.Name)
            .IsUnique();
    }
}