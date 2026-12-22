using System.Globalization;
using System.Text.RegularExpressions;

namespace FetchIt.Services;

/// <summary>
/// UI strings. English is the source text and the key; Spanish is picked from
/// the Windows display language. Engine code keeps its English messages (some
/// are compared by value); <see cref="Translate"/> maps them at display time.
/// </summary>
public static class L
{
    public static string Language { get; set; } = Detect();

    public static bool IsSpanish => Language == "es";

    internal static string Detect()
    {
        try
        {
            var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return two.Equals("es", StringComparison.OrdinalIgnoreCase) ? "es" : "en";
        }
        catch
        {
            return "en";
        }
    }

    /// <summary>Translate a fixed UI string.</summary>
    public static string T(string english)
        => IsSpanish && Es.TryGetValue(english, out var es) ? es : english;

    /// <summary>Translate a runtime message that may carry numbers or names.</summary>
    public static string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text) || !IsSpanish)
            return text ?? "";
        if (Es.TryGetValue(text, out var exact))
            return exact;
        foreach (var (pattern, replacement) in Patterns)
        {
            if (pattern.IsMatch(text))
                return pattern.Replace(text, replacement);
        }

        return text;
    }

    public static string Format(string english, params object[] args)
        => string.Format(CultureInfo.CurrentCulture, T(english), args);

    // Main window
    public static string AppTitle => "fetch it";
    public static string EmptyHint => T("Paste a link, then Fetch.");
    public static string SaveFolderTip => T("Save folder");
    public static string LinkLabel => T("Link");
    public static string UpdatesTip => T("Updates");
    public static string ThemeTip => T("Theme");
    public static string Fetch => "Fetch";
    public static string Stop => T("Stop");
    public static string Download => T("Download");
    public static string OpenFolder => T("Open folder");
    public static string SeparateNoPeople => T("Set aside without people");
    public static string SeparateUnchecked => T("Set aside unchecked");
    public static string ReviewUnchecked => T("Files without people start unchecked.");
    public static string ParallelTip => T("Simultaneous downloads");
    public static string FilesAtOnce => T("Files at once");
    public static string LinksAtOnce => T("Links at once");
    public static string RemoveFromList => T("Remove from the list");
    public static string SelectAll => T("Select all");
    public static string SelectNone => T("Select none");
    public static string WithoutPeople => T("Without people");
    public static string Downloads => T("Downloads");
    public static string Footer => $"fetch it {AppVersion.Current.ToString(3)} · © 2026 stuckinowhere · MIT";
    public static string More(int count) => Format("+{0} more", count);

    // Dialogs
    public static string Error => T("Error");
    public static string Saved => T("Saved");
    public static string Ok => "OK";
    public static string Cancel => T("Cancel");
    public static string NotNow => T("Not now");
    public static string Clipboard => T("Clipboard");
    public static string Paste => T("Paste");
    public static string PasteThisLink => T("Paste this link?");
    public static string AlreadySaved => T("ALREADY SAVED");
    public static string Replace => T("Replace");
    public static string KeepBoth => T("Keep both");
    public static string PhotosOnly => T("Photos only");
    public static string PhotosAndVideos => T("Photos and videos");
    public static string Skip => T("Skip");
    public static string Quality => T("QUALITY");
    public static string InstagramSignIn => T("Sign in to Instagram. Chrome can stay open.");
    public static string XSignIn => T("Sign in to X. Chrome can stay open.");
    public static string AccountTip => T("Account");
    public static string Accounts => T("ACCOUNTS");
    public static string SignIn => T("Sign in");
    public static string SignOut => T("Sign out");
    public static string Close => T("Close");
    public static string AccountNote => T("Instagram and X only show some posts after you sign in. You stay signed in here. Your password is not saved.");
    public static string Later => T("Later");
    public static string Install => T("Install");
    public static string Open => T("Open");

    private static readonly Dictionary<string, string> Es = new(StringComparer.Ordinal)
    {
        ["Paste a link, then Fetch."] = "Pega un enlace y pulsa Fetch.",
        ["Save folder"] = "Carpeta de guardado",
        ["Updates"] = "Actualizaciones",
        ["Theme"] = "Tema",
        ["Stop"] = "Parar",
        ["Download"] = "Descargar",
        ["Open folder"] = "Abrir carpeta",
        ["Downloads"] = "Descargas",
        ["+{0} more"] = "+{0} más",
        ["Error"] = "Error",
        ["Saved"] = "Guardado",
        ["Cancel"] = "Cancelar",
        ["Not now"] = "Ahora no",
        ["Clipboard"] = "Portapapeles",
        ["Paste"] = "Pegar",
        ["Paste this link?"] = "¿Pegar este enlace?",
        ["ALREADY SAVED"] = "YA GUARDADO",
        ["Replace"] = "Reemplazar",
        ["Keep both"] = "Conservar ambos",
        ["Photos only"] = "Solo fotos",
        ["Photos and videos"] = "Fotos y vídeos",
        ["{0:N0} photos and {1:N0} videos. What do you want to save?"] = "{0:N0} fotos y {1:N0} vídeos. ¿Qué quieres guardar?",
        ["Skip"] = "Omitir",
        ["QUALITY"] = "CALIDAD",
        ["Pick a quality for “{0}”."] = "Elige la calidad para “{0}”.",
        ["Sign in to Instagram. Chrome can stay open."] = "Inicia sesión en Instagram. Chrome puede seguir abierto.",
        ["Sign in to X. Chrome can stay open."] = "Inicia sesión en X. Chrome puede seguir abierto.",
        ["Account"] = "Cuenta",
        ["ACCOUNTS"] = "CUENTAS",
        ["Sign in"] = "Iniciar sesión",
        ["Finish signing in in the window that opened."] = "Termina de iniciar sesión en la ventana que se ha abierto.",
        ["Sign out"] = "Cerrar sesión",
        ["Close"] = "Cerrar",
        ["Signed in"] = "Sesión iniciada",
        ["Signed in until {0}"] = "Sesión iniciada hasta el {0}",
        ["Not signed in"] = "Sin sesión",
        ["Session expired. Sign in again."] = "La sesión caducó. Inicia sesión otra vez.",
        ["Instagram and X only show some posts after you sign in. You stay signed in here. Your password is not saved."] =
            "Instagram y X solo muestran algunas publicaciones con la sesión iniciada. Aquí se queda iniciada. Tu contraseña no se guarda.",
        ["Later"] = "Más tarde",
        ["Install"] = "Instalar",
        ["Open"] = "Abrir",
        ["+1 more"] = "+1 más",
        ["UPDATE AVAILABLE"] = "ACTUALIZACIÓN DISPONIBLE",
        ["UPDATE CHECK"] = "ACTUALIZACIONES",
        ["UP TO DATE"] = "AL DÍA",
        ["UPDATE FAILED"] = "ACTUALIZACIÓN FALLIDA",
        ["fetch it {0} is ready. Install now? The app will close, then open again."] =
            "fetch it {0} está lista. ¿Instalar ahora? La app se cerrará y volverá a abrirse.",
        ["fetch it {0} is ready. Open the release page to get the setup."] =
            "fetch it {0} está lista. Abre la página de la versión para descargar el instalador.",
        ["Could not check for updates. Try again when you are online."] =
            "No se pudo comprobar si hay actualizaciones. Inténtalo con conexión.",
        ["You are on {0}."] = "Tienes la versión {0}.",
        ["Installing…"] = "Instalando…",
        ["Downloading update…"] = "Descargando actualización…",

        // Status line
        ["Reading link…"] = "Leyendo enlace…",
        ["Reading public profile…"] = "Leyendo perfil público…",
        ["Reading the whole profile…"] = "Leyendo todo el perfil…",
        ["Reading posts…"] = "Leyendo publicaciones…",
        ["about {0} s left"] = "quedan unos {0} s",
        ["about {0} min left"] = "quedan unos {0} min",
        ["Saving…"] = "Guardando…",
        ["Getting tools…"] = "Preparando herramientas…",
        ["tools"] = "herramientas",
        ["Sign in to Instagram…"] = "Inicia sesión en Instagram…",
        ["Sign in to X…"] = "Inicia sesión en X…",
        ["Opening X in Chrome…"] = "Abriendo X en Chrome…",
        ["Trying another reader…"] = "Probando otro lector…",
        ["Merging…"] = "Uniendo…",
        ["Finishing…"] = "Terminando…",
        ["Saved to {0}."] = "Guardado en {0}.",
        ["Already saved in {0}."] = "Ya guardado en {0}.",
        ["{0} of {1} selected"] = "{0} de {1} seleccionados",
        ["Simultaneous downloads"] = "Descargas simultáneas",
        ["Files at once"] = "Archivos a la vez",
        ["Links at once"] = "Enlaces a la vez",
        ["Remove from the list"] = "Quitar de la lista",
        ["Waiting…"] = "En espera…",
        ["Stopped."] = "Detenido.",
        ["Download {0}"] = "Descargar {0}",
        ["Select all"] = "Marcar todos",
        ["Select none"] = "Desmarcar todos",
        ["The connection went quiet. Try again."] = "La conexión dejó de responder. Inténtalo de nuevo.",
        ["Link"] = "Enlace",
        ["Reading the whole profile… {0} files · {1}"] = "Leyendo perfil completo… {0} archivos · {1}",
        ["Instagram asked to wait until {0}. It continues by itself. {1} files · {2}"] = "Instagram pidió esperar hasta las {0}. Sigue solo. {1} archivos · {2}",
        ["Reading posts… {0} files · {1}"] = "Leyendo publicaciones… {0} archivos · {1}",
        ["X asked to wait until {0}. It continues by itself. {1} files · {2}"] = "X pidió esperar hasta las {0}. Sigue solo. {1} archivos · {2}",
        ["Partial list"] = "Lista parcial",
        ["Set aside without people"] = "Apartar sin personas",
        ["Set aside unchecked"] = "Apartar desmarcadas",
        ["Files without people start unchecked."] = "Los archivos sin personas salen desmarcados.",
        ["Without people"] = "Sin personas",
        ["Getting the people detector…"] = "Preparando detector de personas…",
        ["Checking {0} of {1}…"] = "Revisando {0} de {1}…",
        ["Checking people…"] = "Buscando personas…",
        ["Moved to {0}: {1}."] = "Movidos a {0}: {1}.",
        ["Could not read: {0}."] = "No se pudieron leer: {0}.",

        // Engine messages (English stays the in-code value)
        ["Not a link."] = "No es un enlace.",
        ["Fetch first."] = "Primero pulsa Fetch.",
        ["Windows blocked that folder. Pick another save folder."] = "Windows bloqueó esa carpeta. Elige otra carpeta.",
        ["That site took too long. Try again."] = "Ese sitio tardó demasiado. Inténtalo de nuevo.",
        ["Could not read that link."] = "No se pudo leer ese enlace.",
        ["Could not fetch that video."] = "No se pudo descargar ese vídeo.",
        ["Could not save those files."] = "No se pudieron guardar esos archivos.",
        ["Could not save that file."] = "No se pudo guardar ese archivo.",
        ["Could not check for updates."] = "No se pudo comprobar si hay actualizaciones.",
        ["Could not install yt-dlp or ffmpeg."] = "No se pudo instalar yt-dlp o ffmpeg.",
        ["Could not start the installer."] = "No se pudo iniciar el instalador.",
        ["Update installed. Close fetch it and open it again."] = "Actualización instalada. Cierra fetch it y vuelve a abrirlo.",
        ["UPDATE INSTALLED"] = "ACTUALIZACIÓN INSTALADA",
        ["Only public profiles."] = "Solo perfiles públicos.",
        ["This Instagram link has only videos. Instagram saves photos only."] =
            "Este enlace de Instagram solo tiene vídeos. Instagram guarda solo fotos.",
        ["Instagram hid the posts. Sign in when asked. Chrome can stay open."] =
            "Instagram ocultó las publicaciones. Inicia sesión cuando se pida. Chrome puede seguir abierto.",
        ["X requires a signed-in session for hashtags and search. Sign in when asked. Chrome can stay open."] =
            "X pide iniciar sesión para hashtags y búsquedas. Inicia sesión cuando se pida. Chrome puede seguir abierto.",
        ["X restricted search for this account. Check your X account or sign in again."] =
            "X restringió las búsquedas en esta cuenta. Revisa tu cuenta de X o inicia sesión con otra.",
        ["No images were found in those X posts."] =
            "No se encontraron imágenes en esas publicaciones de X.",
        ["Google Chrome is required to read X hashtags and search links."] =
            "Hace falta Google Chrome para leer hashtags y búsquedas de X.",
        ["Paste a Bunkr file or album link, not the homepage."] = "Pega un enlace de archivo o álbum de Bunkr, no la portada.",
        ["That stream is protected."] = "Ese stream está protegido.",
        ["That site wants a signed-in session. Close Chrome, then paste the link again."] =
            "Ese sitio pide una sesión iniciada. Cierra Chrome y pega el enlace otra vez.",
        ["That site changed. Try again after an update."] = "Ese sitio cambió. Prueba tras una actualización.",
        ["GoFile dropped the connection. Try again."] = "GoFile cortó la conexión. Inténtalo de nuevo.",
        ["GoFile dropped the connection. Try Download again."] = "GoFile cortó la conexión. Pulsa Descargar otra vez.",
        ["GoFile is blocked on this network. Try a VPN."] = "GoFile está bloqueado en esta red. Prueba con una VPN.",
        ["Kemono's media servers are not responding. Try again later."] = "Los servidores de Kemono no responden. Inténtalo más tarde.",
        ["Not a GoFile link."] = "No es un enlace de GoFile.",
        ["Update file failed verification."] = "El archivo de actualización no pasó la verificación.",
        ["That release has no SHA256SUMS.txt, so it cannot be verified."] =
            "Esa versión no tiene SHA256SUMS.txt y no se puede verificar.",
        ["No compatible installer found for this release."] = "No hay instalador compatible en esa versión.",
        ["Could not install the update."] = "No se pudo instalar la actualización.",

        // Media summary
        ["1 video"] = "1 vídeo",
        ["{0} videos"] = "{0} vídeos",
        ["1 image"] = "1 imagen",
        ["{0} images"] = "{0} imágenes",
        ["IMAGE"] = "IMAGEN",
        ["VIDEO"] = "VÍDEO",
        ["less than 0.1 MB left"] = "menos de 0.1 MB restantes"
    };

    private static readonly (Regex Pattern, string Replacement)[] Patterns =
    [
        (new Regex(@"^Saved (\d+) of (\d+) files\.$", RegexOptions.CultureInvariant), "Guardados $1 de $2 archivos."),
        (new Regex(@"^Reading the whole profile… (\d+:\d\d)$", RegexOptions.CultureInvariant), "Leyendo todo el perfil… $1"),
        (new Regex(@"^Reading posts… (\d+:\d\d)$", RegexOptions.CultureInvariant), "Leyendo publicaciones… $1"),
        (new Regex(@"^Reading link… (\d+:\d\d)$", RegexOptions.CultureInvariant), "Leyendo enlace… $1"),
        (new Regex(@"^Saved (\d+) files \((\d+) as previews\)\.", RegexOptions.CultureInvariant), "Guardados $1 archivos ($2 como vistas previas)."),
        (new Regex(@" MB left$", RegexOptions.CultureInvariant), " MB restantes"),
        (new Regex(@"^Saved to (.+)\.$", RegexOptions.CultureInvariant), "Guardado en $1."),
        (new Regex(@"^Already in (.+)\.$", RegexOptions.CultureInvariant), "Ya está en $1.")
    ];
}
