# Adding a New Language to Kerkenez Music

Kerkenez Music discovers all `ILanguage` implementations in `KerkenezMusic.Core` automatically via reflection.

## Steps
1. Create a new file under `src/KerkenezMusic.Core/Languages/`, e.g. `GermanLanguage.cs`.
2. Inherit from `BaseLanguage`:
   ```csharp
   namespace KerkenezMusic.Core.Languages;

   public sealed class GermanLanguage : BaseLanguage
   {
       public override string Code => "de";
       public override string Name => "Deutsch";
       public override string EnglishName => "German";
       public override string FlagEmoji => "🇩🇪";

       protected override void InitTranslations()
       {
           Set(StringKeys.AppTitle, "Kerkenez Musik");
           // Translate every constant defined in StringKeys.cs
       }
   }
   ```
3. Run `dotnet test` — `LocalizationTests.AllLanguages_CoverEveryStringKey` automatically validates key parity against `StringKeys`.
