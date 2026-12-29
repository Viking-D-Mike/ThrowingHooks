using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GarfioMod
{
    // Todo lo que distingue al hacha del arpón: modelos, forma, ajustes y tienda
    public class Arma
    {
        public string Clave;                 // para el log ("Hacha", "Arpon")
        public string Nombre;                // nombre dentro del juego
        public string Prefab, PrefabVuelo;   // nombres en garfio_bundle
        public int Indice;                   // posición fija en la lista de objetos del juego
        public bool Gira;                    // el hacha da vueltas al volar; el arpón va de punta
        public float Hundir;                 // cuánto se mete al clavarse (m)
        public float Vel;                    // velocidad en el aire (m/s)
        public float Masa;

        public GameObject Objeto, Vuelo;
        public Vector3 ArgollaLocal, FiloLocal;
        public Vector3 HojaDir = Vector3.right, MangoDir = Vector3.forward;
        public bool Registrado;
        public GameObject Puesto;

        public ConfigEntry<float> ManoDistancia, ManoAltura, ManoLado, GiroX, GiroY, GiroZ;
        public ConfigEntry<string> TiendaEscena, TiendaRaiz;
        public ConfigEntry<float> TiendaX, TiendaY, TiendaZ, TiendaGiro, TiendaInclinacion, TiendaVuelta;
        public ConfigEntry<int> Precio;
        public ConfigEntry<float> ColgX, ColgY, ColgZ, ColgRotX, ColgRotY, ColgRotZ;
    }

    // ============================================================
    // HACHA Y ARPÓN CON CUERDA
    // Llévalos en la mano y pulsa la tecla de usar (R) mirando a algo
    // que flote: vuela, se clava y lo trae tirando de la cuerda.
    // R otra vez suelta la cuerda y vuelve a tu mano.
    // ============================================================
    [BepInPlugin(ID, "VDM Throwing Hooks", "1.0.7")]
    public class Plugin : BaseUnityPlugin
    {
        // Identificador único del mod (no puede coincidir con el de nadie más)
        public const string ID = "vikingdmike.grapplinghook";

        public static Plugin Instancia;
        public static ManualLogSource Log;

        public static Arma Hacha, Arpon, Mikhtaf, Kaginawa;
        public static Arma[] Armas;

        public static System.Type TipoAttachable;
        public static PropertyInfo PropPosColgado, PropGiroColgado;
        private ConfigEntry<KeyCode> teclaLocalizar;
        public static ConfigEntry<float> Brillo;
        public static ConfigEntry<bool> SinReflejos;
        public static ConfigEntry<float> ProbPesca;
        public static ConfigEntry<bool> AyudaApuntar, PuntoMira;
        public static ConfigEntry<string> ModoTrayectoria;   // Arc / Landing spot / Off
        public static ConfigEntry<string> ModoVuelo;
        public static ConfigEntry<float> ManoX, ManoY, ManoZ;   // lo que cada jugador mueve el objeto en la mano (barras en F1)
        private static readonly Dictionary<Material, Color> coloresOriginales = new Dictionary<Material, Color>();

        // Cuerda y vuelo
        private const float Alcance = 40f;      // hasta dónde llega (m)
        private const float Recoger = 2f;       // a qué velocidad recoges cuerda (m/s)
        private const float CuerdaMin = 0.9f;   // lo mínimo que recoges (m)
        private const float Rigidez = 15f;
        private const float TiroMax = 35f;
        private const float Freno = 2f;
        private const float TiempoMax = 40f;

        private enum Fase { Nada, Volando, Pescando, Clavada, Volviendo }
        private Fase fase = Fase.Nada;
        private Arma arma;                      // lo que se ha lanzado (hacha o arpón)
        private GarfioItem lanzadora;           // el que llevas en la mano
        private GameObject copia;               // el que vuela
        private ShipItem objetivo;
        private Rigidbody cuerpo;
        private Vector3 desde, hasta;           // puntos del vuelo (por donde va el filo o la punta)
        private Vector3 golpeLocal;             // dónde se clava, respecto al objeto
        private float vueltas;
        private float tVuelo, durVuelo, giro;
        private float largo, inicio, tLanzado;
        private LineRenderer cuerda;
        private bool pescar;                    // el arpón ha caído al mar y ha salido pez
        private const float NivelMar = 0f;

        // Altura real del mar en un punto (con sus olas), preguntando al oceano del juego (Crest).
        // Se hace por reflexion para no depender de la libreria de Crest al compilar. Si no se puede, 0.
        private static object ayudanteMar;
        private static MethodInfo mInitMar, mSampleMar;
        private static object[] argsInitMar, argsSampleMar = new object[1];
        private static bool marBuscado;
        private static float ultimaAlturaMar;
        public static float AlturaMar(Vector3 p)
        {
            if (!marBuscado)
            {
                marBuscado = true;
                try
                {
                    System.Type t = null;
                    foreach (Assembly asm in System.AppDomain.CurrentDomain.GetAssemblies()) { t = asm.GetType("Crest.SampleHeightHelper"); if (t != null) break; }
                    if (t != null)
                    {
                        ayudanteMar = System.Activator.CreateInstance(t);
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                        {
                            ParameterInfo[] ps = m.GetParameters();
                            if (m.Name == "Init" && ps.Length >= 1 && ps[0].ParameterType == typeof(Vector3) && mInitMar == null) { mInitMar = m; argsInitMar = new object[ps.Length]; for (int i = 0; i < ps.Length; i++) argsInitMar[i] = ps[i].ParameterType == typeof(float) ? (object)30f : ps[i].ParameterType == typeof(bool) ? (object)true : null; }
                            if (m.Name == "Sample" && ps.Length == 1 && ps[0].ParameterType == typeof(float).MakeByRefType()) mSampleMar = m;
                        }
                    }
                    Log.LogDebug("MAR: altura de las olas " + (mInitMar != null && mSampleMar != null ? "disponible" : "no disponible (se usa 0)"));
                }
                catch (System.Exception e) { Log.LogWarning("MAR: no puedo preguntar la altura del mar: " + e.Message); }
            }
            if (ayudanteMar == null || mInitMar == null || mSampleMar == null) return NivelMar;
            try
            {
                argsInitMar[0] = p;
                mInitMar.Invoke(ayudanteMar, argsInitMar);
                argsSampleMar[0] = 0f;
                if ((bool)mSampleMar.Invoke(ayudanteMar, argsSampleMar)) ultimaAlturaMar = (float)argsSampleMar[0];
            }
            catch { }
            return ultimaAlturaMar;
        }
        private float gravedad = 9.81f / 3f;   // gravedad suave: se nota la curva, pero de cerca va casi recta (realista: 9,81)
        private bool clasico;                 // este lanzamiento va en modo clasico
        private Vector3 posVuelo, velVuelo;           // donde va la punta (o el filo) y a que velocidad
        private float recorrido;
        private static readonly RaycastHit[] golpesVuelo = new RaycastHit[16];

        public bool Ocupada { get { return fase != Fase.Nada; } }

        private void Awake()
        {
            Instancia = this;
            useGUILayout = false;   // el punto de mira no usa GUILayout: asi OnGUI no crea basura cada fotograma
            Log = Logger;

            Hacha = new Arma { Clave = "Hacha", Nombre = "grappling axe", Prefab = "hacha", PrefabVuelo = "hacha_vuelo",
                Indice = 24601, Gira = true, Hundir = 0.03f, Vel = 14f, Masa = 2f };
            Arpon = new Arma { Clave = "Arpon", Nombre = "harpoon", Prefab = "arpon_con_cuerda", PrefabVuelo = "arpon_vuelo",
                Indice = 24602, Gira = false, Hundir = 0.3f, Vel = 20f, Masa = 3f };
            Mikhtaf = new Arma { Clave = "Mikhtaf", Nombre = "mikhtaf", Prefab = "mikhtaf_con_cuerda", PrefabVuelo = "mikhtaf_vuelo",
                Indice = 24603, Gira = true, Hundir = 0.03f, Vel = 15f, Masa = 1.5f };
            Kaginawa = new Arma { Clave = "Kaginawa", Nombre = "kaginawa", Prefab = "kaginawa_con_cuerda", PrefabVuelo = "kaginawa_vuelo",
                Indice = 24604, Gira = true, Hundir = 0.03f, Vel = 15f, Masa = 1.5f };
            Armas = new[] { Hacha, Arpon, Mikhtaf, Kaginawa };

            // El hacha conserva los nombres de apartado de siempre (así no se pierden tus ajustes)
            Configurar(Hacha, "", "axe", 0.6f, -0.1f, 0f, new Vector3(90f, 0f, -70f), "island 17 M (Mount Malefic)", "island 17 M (mount malefic) scenery", -412.218f, 4.266f, 281.102f, new Vector3(25f, 90f, 0f), 300, new Vector3(0.1f, 0f, -0.1f), new Vector3(90f, 0f, 0f));
            // El mikhtaf, en el mercado de Gold Rock City
            Configurar(Mikhtaf, "Mikhtaf ", "mikhtaf", 0.5f, -0.2f, 0.2f, new Vector3(0f, 0f, 165f), "island 1 A Gold Rock", "island 1 A (gold rock) scenery",
                1544.214f, 7.6f, -375.610f, new Vector3(90f, 0f, 0f), 250, new Vector3(0f, -0.17f, -0.1f), Vector3.zero);
            // El kaginawa, en una mesa de Dragon Cliffs
            Configurar(Kaginawa, "Kaginawa ", "kaginawa", 0.5f, -0.2f, 0.2f, new Vector3(0f, 0f, 165f), "island 9 E Dragon Cliffs", "island 9 E (dragon cliffs) scenery",
                -66.2f, 4.45f, -547.221f, new Vector3(-25f, 0f, 0f), 250, new Vector3(0f, -0.17f, -0.12f), Vector3.zero);
            Configurar(Arpon, "Harpoon ", "harpoon", 0.7f, 0.1f, 0.25f, Vector3.zero, "island 15 M (Fort)", "island 15 M (Fort) scenery", -125.202f, 3.025f, 32.083f, new Vector3(99f, 0f, 36f), 450, new Vector3(0f, -0.2f, -0.1f), new Vector3(-90f, 0f, 0f));

            Brillo = Fijo("Colors", "Brightness", 1f, "Multiplies the colors (1 = as in Blender)");
            SinReflejos = Fijo("Colors", "NoShine", true, "Removes the grey shine of the sky");
            Brillo.SettingChanged += (a, b) => AplicarColores();
            SinReflejos.SettingChanged += (a, b) => AplicarColores();
            ManoX = Config.Bind("Hand position", "Left / right", 0f, new ConfigDescription("Moves the tool in your hand to the left (-) or right (+), in metres", new AcceptableValueRange<float>(-1f, 1f)));
            ManoY = Config.Bind("Hand position", "Down / up", 0f, new ConfigDescription("Moves the tool in your hand down (-) or up (+), in metres", new AcceptableValueRange<float>(-1f, 1f)));
            ManoZ = Config.Bind("Hand position", "Closer / farther", 0f, new ConfigDescription("Moves the tool in your hand closer to you (-) or farther away (+), in metres", new AcceptableValueRange<float>(-1f, 1f)));
            // (El modo "Realistic" esta guardado en _copias/con_modo_realistic por si algun dia se retoma.)
            // Se queda el vuelo de siempre (los objetos a recoger estan quietos: el que se mueve eres tu).
            // El vuelo en parabola ("Aimed flight") queda dentro, solo para pruebas en Debug.
            ModoVuelo = Fijo("Aiming", "Flight mode", "Charged", "Classic, Aimed flight or Charged (testing)");   // PRUEBA: lanzamiento con carga y trayectoria
            PuntoMira = Config.Bind("Aiming", "Crosshair", false, "Shows a small crosshair while holding a throwing item: white, or green when a throw would hook something");
            AyudaApuntar = Fijo("Aiming", "Aim assist", false, "If you miss by a little, the throw still hooks a loose item close to the centre of your view (the crosshair turns green when it will)");
            ModoTrayectoria = Config.Bind("Aiming", "Trajectory", "Arc", new ConfigDescription("While you charge a throw: Arc = the whole flight and a circle where it lands; Landing spot = only a small circle where it lands; Off = throw by eye. Green when it will hook something", new AcceptableValueList<string>("Arc", "Landing spot", "Off")));
            ProbPesca = Fijo("Harpoon Fishing", "Chance", 3f, "Chance (%) of spearing a fish when the harpoon falls into the sea");
            #if DEBUG
            teclaLocalizar = Config.Bind("Testing", "LocateKey", KeyCode.F10, "Writes in the log what you are looking at (to place shops)");
#endif

            Config.Save();   // deja en el archivo de opciones solo las que se ven en F1

            CargarPaquete();
            Harmony.CreateAndPatchAll(typeof(ParcheDirectorio), ID);
            Harmony.CreateAndPatchAll(typeof(ParcheLanzar), ID);
            PararRueda();
            if (PrefabsDirectory.instance != null)
            {
                Insertar(PrefabsDirectory.instance);
                AccessTools.Method(typeof(PrefabsDirectory), "PopulateShipItems").Invoke(PrefabsDirectory.instance, null);
            }
            SceneManager.sceneLoaded += (e, m) =>
            {
                foreach (Arma a in Armas) if (a.Objeto != null && e.name == a.TiendaEscena.Value) StartCoroutine(PonerEnTienda(a));
            };
            StartCoroutine(RegistrarColgado());
            Logger.LogInfo("VDM Throwing Hooks cargado");
        }



        // Ajustes de desarrollo (mano, tienda, gancho, colores, pesca): en Debug salen en F1 para colocarlo todo;
        // en Release valen siempre lo del codigo y no salen en F1 ni en el archivo de opciones.
        private ConfigEntry<T> Fijo<T>(string apartado, string clave, T valor, string texto)
        {
            ConfigEntry<T> e = Config.Bind(apartado, clave, valor, texto);
#if !DEBUG
            e.Value = valor;              // lo que hubiera guardado de antes no cuenta
            Config.Remove(e.Definition);  // fuera de F1 y del archivo (el valor sigue funcionando)
#endif
            return e;
        }

        private void Configurar(Arma a, string pre, string cosa, float dist, float alto, float lado, Vector3 giro, string escena, string raiz, float x, float y, float z, Vector3 tienda, int precio, Vector3 colg, Vector3 colgGiro)
        {
            a.ManoDistancia = Fijo(pre + "Hand", "Distance", dist, "Distance from the camera when held");
            a.ManoAltura = Fijo(pre + "Hand", "Height", alto, "Height when held");
            a.ManoLado = Fijo(pre + "Hand", "Side", lado, "Moves it to the right (+) or left (-) when held");
            a.GiroX = Fijo(pre + "Hand", "RotX", giro.x, "Rotation X when held");
            a.GiroY = Fijo(pre + "Hand", "RotY", giro.y, "Rotation Y when held");
            a.GiroZ = Fijo(pre + "Hand", "RotZ", giro.z, "Rotation Z when held");
            a.TiendaEscena = Fijo(pre + "Shop", "Scene", escena, "Island scene of the " + cosa + " shop");
            a.TiendaRaiz = Fijo(pre + "Shop", "Root", raiz, "Island root object");
            a.TiendaX = Fijo(pre + "Shop", "PosX", x, "Shop position X");
            a.TiendaY = Fijo(pre + "Shop", "PosY", y, "Shop position Y");
            a.TiendaZ = Fijo(pre + "Shop", "PosZ", z, "Shop position Z");
            a.TiendaGiro = Fijo(pre + "Shop", "Rotation", tienda.x, "Shop rotation");
            a.TiendaInclinacion = Fijo(pre + "Shop", "Tilt", tienda.y, "Shop tilt (90 = lying)");
            a.TiendaVuelta = Fijo(pre + "Shop", "Roll", tienda.z, "Shop roll (turns it over its own length)");
            a.Precio = Fijo(pre + "Shop", "Price", precio, "Price");
            a.TiendaEscena.SettingChanged += (o, e) => CambiarTienda(a);
            a.TiendaRaiz.SettingChanged += (o, e) => CambiarTienda(a);
            a.ColgX = Fijo(pre + "Hook", "PosX", colg.x, "Offset X when hanging on a hook (HooksHangMore)");
            a.ColgY = Fijo(pre + "Hook", "PosY", colg.y, "Offset Y when hanging on a hook");
            a.ColgZ = Fijo(pre + "Hook", "PosZ", colg.z, "Offset Z when hanging on a hook");
            a.ColgRotX = Fijo(pre + "Hook", "RotX", colgGiro.x, "Rotation X when hanging on a hook");
            a.ColgRotY = Fijo(pre + "Hook", "RotY", colgGiro.y, "Rotation Y when hanging on a hook");
            a.ColgRotZ = Fijo(pre + "Hook", "RotZ", colgGiro.z, "Rotation Z when hanging on a hook");
        }

        // ---------------- Carga del paquete y registro ----------------

        private void CargarPaquete()
        {
            string ruta = Path.Combine(Path.GetDirectoryName(Info.Location), "garfio_bundle");
            if (!File.Exists(ruta)) { Logger.LogError("No encuentro garfio_bundle en " + ruta); return; }
            AssetBundle paquete = AssetBundle.LoadFromFile(ruta);
            if (paquete == null) { Logger.LogError("No he podido abrir garfio_bundle"); return; }

            foreach (Arma a in Armas)
            {
                GameObject obj = paquete.LoadAsset<GameObject>(a.Prefab);
                GameObject vuelo = paquete.LoadAsset<GameObject>(a.PrefabVuelo);
                if (obj == null || vuelo == null) { Logger.LogError("Faltan prefabs de " + a.Clave + " en garfio_bundle"); continue; }

                AjustarColores(obj);
                AjustarColores(vuelo);

                GarfioItem item = a == Hacha ? (GarfioItem)obj.AddComponent<HachaItem>() : a == Arpon ? (GarfioItem)obj.AddComponent<ArponItem>() : a == Mikhtaf ? (GarfioItem)obj.AddComponent<MikhtafItem>() : obj.AddComponent<KaginawaItem>();
                item.holdDistance = a.ManoDistancia.Value;
                item.holdHeight = a.ManoAltura.Value;
                item.furniturePlaceHeight = 0.04f;
                item.mass = a.Masa;
                item.value = a.Precio.Value;
                item.name = a.Nombre;
                item.category = TransactionCategory.toolsAndSupplies;
                item.inventoryScale = 1f;
                item.floaterHeight = 1.6f;
                // El juego hace flotar un objeto si buoyancy / masa >= 1. Todos flotan, para no perderlos en el mar.
                item.buoyancy = a.Masa * 1.6f;
                item.allowPlacingItems = true;
                SaveablePrefab guardable = obj.AddComponent<SaveablePrefab>();
                guardable.prefabIndex = a.Indice;

                a.Objeto = obj;
                a.Vuelo = vuelo;
                BuscarGeometria(a);
            }
        }

        private void AjustarColores(GameObject go)
        {
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
                foreach (Material m in r.sharedMaterials)
                    if (m != null && m.HasProperty("_Color") && !coloresOriginales.ContainsKey(m))
                    {
                        // Blender guarda el color en "lineal", pero Unity lo lee como si fuera el color que ves (sRGB),
                        // así que lo oscurece otra vez. Lo pasamos al color que se ve en Blender.
                        Color c = m.color;
                        coloresOriginales[m] = new Color(Mathf.LinearToGammaSpace(c.r), Mathf.LinearToGammaSpace(c.g), Mathf.LinearToGammaSpace(c.b), c.a);
                        Logger.LogDebug("COLOR: " + m.name + " pasa de " + c + " a " + coloresOriginales[m]);
                    }
            AplicarColores();
        }

        // Aplica el brillo y quita (o devuelve) el reflejo gris del cielo. Se puede cambiar en vivo con F1.
        public static void AplicarColores()
        {
            foreach (KeyValuePair<Material, Color> par in coloresOriginales)
            {
                Material m = par.Key;
                if (m == null) continue;
                Color c = par.Value;
                float k = Brillo.Value;
                m.color = new Color(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), c.a);
                bool sin = SinReflejos.Value;
                // Hierro mate, aunque en Blender se haya puesto "Metálico" (en el juego lo vuelve gris y apagado)
                if (sin && m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
                if (sin && m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0f);
                if (m.HasProperty("_SpecularHighlights")) m.SetFloat("_SpecularHighlights", sin ? 0f : 1f);
                if (m.HasProperty("_GlossyReflections")) m.SetFloat("_GlossyReflections", sin ? 0f : 1f);
                if (sin) { m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); m.EnableKeyword("_GLOSSYREFLECTIONS_OFF"); }
                else { m.DisableKeyword("_SPECULARHIGHLIGHTS_OFF"); m.DisableKeyword("_GLOSSYREFLECTIONS_OFF"); }
            }
        }

        // Mira la forma del modelo que vuela: dónde está la argolla (el extremo del mango o del palo),
        // hacia dónde va el mango, y dónde está el filo (hacha) o la punta (arpón)
        private void BuscarGeometria(Arma a)
        {
            GameObject go = a.Vuelo;
            List<Vector3> puntos = new List<Vector3>();
            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                if (!mf.sharedMesh.isReadable) { Logger.LogWarning("El modelo " + a.PrefabVuelo + " no tiene Read/Write activado en Unity"); continue; }
                Matrix4x4 m = go.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                foreach (Vector3 v in mf.sharedMesh.vertices) puntos.Add(m.MultiplyPoint3x4(v));
            }
            if (puntos.Count == 0) { Logger.LogWarning("No puedo leer la forma de " + a.Clave + ": uso valores por defecto"); return; }

            Bounds b = new Bounds(puntos[0], Vector3.zero);
            foreach (Vector3 p in puntos) b.Encapsulate(p);
            int eje = (b.size.x >= b.size.y && b.size.x >= b.size.z) ? 0 : (b.size.y >= b.size.z ? 1 : 2);
            float min = b.min[eje], max = b.max[eje], largoTotal = max - min;

            // Los dos extremos del eje largo: el más estrecho es el de la argolla, el otro el de la cabeza
            List<Vector3> extMin = new List<Vector3>(), extMax = new List<Vector3>();
            List<Vector3> extMin2 = new List<Vector3>(), extMax2 = new List<Vector3>();
            foreach (Vector3 p in puntos)
            {
                if (p[eje] <= min + largoTotal * 0.06f) extMin.Add(p);
                if (p[eje] >= max - largoTotal * 0.25f) extMax.Add(p);
                if (p[eje] >= max - largoTotal * 0.06f) extMax2.Add(p);
                if (p[eje] <= min + largoTotal * 0.25f) extMin2.Add(p);
            }
            // Hacha: se mira la puntita de cada extremo. Arpón: un cuarto de cada extremo
            // (la punta de la hoja es fina, pero con las púas es mucho más ancha que la argolla)
            bool argollaEnMin = a.Gira ? Ancho(extMin) < Ancho(extMax2) : Ancho(extMin2) < Ancho(extMax);
            List<Vector3> ladoArgolla = argollaEnMin ? extMin : extMax2;
            List<Vector3> ladoCabeza = argollaEnMin ? extMax : extMin2;

            // La argolla: el punto medio del extremo (en el arpón, solo la puntita final del palo)
            if (a.Gira) a.ArgollaLocal = Media(ladoArgolla);
            else
            {
                List<Vector3> fin = new List<Vector3>();
                foreach (Vector3 p in puntos)
                    if (argollaEnMin ? p[eje] <= min + 0.04f : p[eje] >= max - 0.04f) fin.Add(p);
                a.ArgollaLocal = Media(fin);
            }
            Vector3 cabeza = Media(ladoCabeza);
            a.MangoDir = (cabeza - a.ArgollaLocal).normalized;

            // Lo que más se aleja de la línea del mango: en el hacha es el filo; en el arpón, una púa
            float mejor = -1f;
            Vector3 lejos = Vector3.zero;
            foreach (Vector3 p in ladoCabeza)
            {
                Vector3 r = p - a.ArgollaLocal;
                Vector3 fuera = r - Vector3.Project(r, a.MangoDir);
                if (fuera.sqrMagnitude > mejor) { mejor = fuera.sqrMagnitude; lejos = p; a.HojaDir = fuera.normalized; }
            }
            if (a.Gira) a.FiloLocal = lejos;
            else
            {
                // La punta del arpón: el punto que más lejos queda de la argolla, a lo largo del palo
                float m2 = float.MinValue;
                foreach (Vector3 p in ladoCabeza)
                {
                    float d = Vector3.Dot(p - a.ArgollaLocal, a.MangoDir);
                    if (d > m2) { m2 = d; a.FiloLocal = p; }
                }
            }
            Logger.LogDebug(a.Clave + ": argolla " + a.ArgollaLocal.ToString("F3") + ", filo/punta " + a.FiloLocal.ToString("F3") +
                ", mango hacia " + a.MangoDir.ToString("F2") + ", hoja/pua hacia " + a.HojaDir.ToString("F2"));
        }

        private static float Ancho(List<Vector3> ps)
        {
            if (ps.Count == 0) return float.MaxValue;
            Bounds b = new Bounds(ps[0], Vector3.zero);
            foreach (Vector3 p in ps) b.Encapsulate(p);
            return b.size.sqrMagnitude;
        }

        private static Vector3 Media(List<Vector3> ps)
        {
            Vector3 s = Vector3.zero;
            foreach (Vector3 p in ps) s += p;
            return ps.Count > 0 ? s / ps.Count : Vector3.zero;
        }

        // Giro al clavarse. Hacha: la hoja hacia delante y el mango hacia arriba.
        // Arpón: la punta hacia delante y las púas a los lados.
        private static Quaternion GiroClavada(Arma a, Vector3 dir)
        {
            Vector3 arriba = Vector3.up;
            if (Mathf.Abs(Vector3.Dot(dir.normalized, arriba)) > 0.95f) arriba = Vector3.forward;
            if (a.Gira)
                return Quaternion.LookRotation(dir, arriba) * Quaternion.Inverse(Quaternion.LookRotation(a.HojaDir, a.MangoDir));
            Vector3 plano = Vector3.Cross(a.MangoDir, a.HojaDir);
            if (plano.sqrMagnitude < 0.0001f) plano = Vector3.up;
            return Quaternion.LookRotation(dir, arriba) * Quaternion.Inverse(Quaternion.LookRotation(a.MangoDir, plano.normalized));
        }

        // Si el mod HooksHangMore está instalado, le decimos cómo colgar cada objeto (sin depender de él)
        private IEnumerator RegistrarColgado()
        {
            while (PrefabsDirectory.instance == null || !Hacha.Registrado) yield return new WaitForSeconds(1f);
            try
            {
                System.Type tipo = null;
                foreach (Assembly asm in System.AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (tipo == null) tipo = asm.GetType("HooksHangMore.HHM_Plugin");
                    if (TipoAttachable == null) TipoAttachable = asm.GetType("HooksHangMore.AttachableItem");
                }
                if (tipo == null) { Logger.LogInfo("COLGAR: HooksHangMore no esta instalado"); yield break; }
                if (TipoAttachable != null)
                {
                    PropPosColgado = TipoAttachable.GetProperty("PositionOffset", BindingFlags.Public | BindingFlags.Instance);
                    PropGiroColgado = TipoAttachable.GetProperty("RotationOffset", BindingFlags.Public | BindingFlags.Instance);
                }
                MethodInfo metodo = tipo.GetMethod("AddAttachedOffset", BindingFlags.Public | BindingFlags.Static);
                if (metodo == null) { Logger.LogWarning("COLGAR: esta version de HooksHangMore no tiene AddAttachedOffset"); yield break; }
                foreach (Arma a in Armas)
                {
                    if (!a.Registrado) continue;
                    object r = metodo.Invoke(null, new object[] { a.Nombre,
                        new Vector3(a.ColgX.Value, a.ColgY.Value, a.ColgZ.Value), new Vector3(a.ColgRotX.Value, a.ColgRotY.Value, a.ColgRotZ.Value) });
                    Logger.LogDebug("COLGAR: AddAttachedOffset('" + a.Nombre + "') -> " + r);
                }
            }
            catch (System.Exception e) { Logger.LogWarning("COLGAR: no se pudo registrar: " + e.Message); }
        }

        // Modo con carga: la tecla de lanzar del juego (la del raton, si la tienes asi) tambien sirve.
        // Mientras la mantienes, el juego ya cuenta la fuerza; al soltarla, en vez de tirar el arma como un objeto
        // cualquiera, la lanzamos nosotros con su cuerda y con esa fuerza.
        [HarmonyPatch(typeof(GoPointer), "DropItem")]
        private static class ParcheLanzar
        {
            private static bool Prefix(GoPointer __instance)
            {
                if (!CargaLanzamiento() || Instancia == null) return true;
                GarfioItem g = __instance.GetHeldItem() as GarfioItem;
                // Clic izquierdo (soltar) mientras cargas: anula la carga y el arma se queda en la mano
                if (g != null && g.Cargando) { g.CancelarCarga(); Log.LogDebug("CARGA: anulada con el boton de soltar"); return false; }
                // Con el arma ya lanzada, "soltar" (clic izquierdo) no la devuelve al inventario por arte de magia:
                // sueltas lo que traias enganchado, pero sigues con la cuerda en la mano (el arma se queda alli
                // y la recoges manteniendo el boton). Si apuntas a un hueco del inventario, se guarda como siempre.
                if (g != null && Instancia.Volando() && g == Instancia.Lanzadora && !Instancia.AMano())
                {
                    GoPointerButton b = Traverse.Create(__instance).Field("pointedAtButton").GetValue<GoPointerButton>();
                    if (!(b is GPButtonInventorySlot))
                    {
                        Instancia.PulsarCargado();
                        return false;
                    }
                }
                if (g == null || !g.sold || Instancia.Volando()) return true;
                // Solo cuando el juego lo esta lanzando (tiene fuerza acumulada), no al dejarlo en el suelo
                float f = Traverse.Create(__instance).Field("currentThrowPower").GetValue<float>();
                if (f <= 0.05f) return true;
                CargaMira = -1f;
                Instancia.LanzarConFuerza(g, f);
                return false;   // no se suelta de la mano
            }
        }

        // Con el arma lanzada, la de tu mano sigue ahi (invisible). Si movias la rueda del raton al recoger la cuerda, el juego
        // la giraba, o Deft Hands la alejaba, y al volver aparecia torcida o flotando delante. Mientras esta fuera, la rueda no cuenta.
        // (GameInput esta en otra libreria del juego: se busca por su nombre)
        private bool ruedaParada;
        private void PararRueda()
        {
            if (ruedaParada) return;
            System.Type t = AccessTools.TypeByName("GameInput");
            MethodInfo m = t != null ? AccessTools.Method(t, "GetScrollAxis") : null;
            if (m == null || m.ReturnType != typeof(float)) { Logger.LogDebug("RUEDA: no encuentro GameInput.GetScrollAxis"); return; }   // se vuelve a probar al lanzar
            try { new Harmony(ID + ".rueda").Patch(m, new HarmonyMethod(typeof(Plugin), "RuedaQuieta")); ruedaParada = true; }
            catch (System.Exception e) { ruedaParada = true; Logger.LogWarning("RUEDA: " + e.Message); }
        }
        private static bool RuedaQuieta(ref float __result)
        {
            if (Instancia == null || !Instancia.Volando() || Instancia.lanzadora == null || Instancia.lanzadora.held == null) return true;
            __result = 0f;
            return false;
        }

        // Fuerza que lleva el juego mientras mantienes su tecla de lanzar (para dibujar la trayectoria)
        private static FieldInfo campoFuerza;
        private void CargaConTeclaDelJuego()
        {
            if (!CargaLanzamiento() || EnMano == null || EnMano.held == null || fase != Fase.Nada) return;
            if (campoFuerza == null) campoFuerza = typeof(GoPointer).GetField("currentThrowPower", BindingFlags.NonPublic | BindingFlags.Instance);
            if (campoFuerza == null) return;
            float f = (float)campoFuerza.GetValue(EnMano.held);   // el juego la sube mientras mantienes su tecla de lanzar
            if (f <= 0.01f) { if (cargaJuego) { cargaJuego = false; if (CargaMira >= 0f) CargaMira = -1f; } return; }
            cargaJuego = true;
            CargaMira = Mathf.Clamp01(f);
        }
        private bool cargaJuego;

        [HarmonyPatch(typeof(PrefabsDirectory), "Start")]
        private static class ParcheDirectorio
        {
            private static void Prefix(PrefabsDirectory __instance) { Insertar(__instance); }
        }

        private static void Insertar(PrefabsDirectory dir)
        {
            foreach (Arma a in Armas)
            {
                if (a.Objeto == null || a.Registrado) continue;
                if (a.Indice < dir.directory.Length && dir.directory[a.Indice] != null && dir.directory[a.Indice] != a.Objeto)
                {
                    Log.LogError("La posicion " + a.Indice + " ya esta ocupada por otro objeto: no registro " + a.Clave);
                    continue;
                }
                if (a.Indice >= dir.directory.Length)
                {
                    GameObject[] nueva = new GameObject[a.Indice + 1];
                    dir.directory.CopyTo(nueva, 0);
                    dir.directory = nueva;
                }
                dir.directory[a.Indice] = a.Objeto;
                a.Registrado = true;
                Log.LogDebug(a.Clave + " registrado en la posicion " + a.Indice);
            }
        }

        // Si cambias la isla de la tienda en F1, se quita de donde estaba y se pone en la nueva (si está cargada)
        private void CambiarTienda(Arma a)
        {
            if (a.Puesto != null) { a.Puesto.name = "viejo"; a.Puesto.transform.SetParent(null); Destroy(a.Puesto); }
            a.Puesto = null;
            if (a.Objeto != null && SceneManager.GetSceneByName(a.TiendaEscena.Value).isLoaded) StartCoroutine(PonerEnTienda(a));
        }

        private IEnumerator PonerEnTienda(Arma a)
        {
            while (!a.Registrado) yield return new WaitForSeconds(1f);
            GameObject raiz = null;
            for (int i = 0; i < 30 && raiz == null; i++)
            {
                Scene escena = SceneManager.GetSceneByName(a.TiendaEscena.Value);
                if (escena.isLoaded)
                    foreach (GameObject c in escena.GetRootGameObjects()) if (c.name == a.TiendaRaiz.Value) { raiz = c; break; }
                if (raiz == null) yield return new WaitForSeconds(1f);
            }
            if (raiz == null) { Logger.LogError("TIENDA: no encuentro " + a.TiendaRaiz.Value); yield break; }
            string nombre = a.Prefab + " spawner";
            if (raiz.transform.Find(nombre) != null) yield break;

            a.Puesto = new GameObject(nombre);
            a.Puesto.transform.parent = raiz.transform;
            a.Puesto.transform.localPosition = new Vector3(a.TiendaX.Value, a.TiendaY.Value, a.TiendaZ.Value);
            a.Puesto.transform.localRotation = Quaternion.Euler(a.TiendaInclinacion.Value, a.TiendaGiro.Value, a.TiendaVuelta.Value);
            a.Puesto.AddComponent<MeshFilter>().sharedMesh = a.Objeto.GetComponentInChildren<MeshFilter>().sharedMesh;
            a.Puesto.AddComponent<MeshRenderer>();
            a.Puesto.AddComponent<ShopItemSpawner>().itemPrefab = a.Objeto;
            Logger.LogDebug("TIENDA: " + a.Clave + " a la venta en " + a.TiendaRaiz.Value);
        }

        // ---------------- Cada fotograma ----------------

        // El juego, al alejarte del origen, desplaza de golpe todo el mundo cientos de metros (FloatingOriginManager:
        // mueve todos sus hijos). Lo que vuela va colgado de ese "mundo" para moverse con el, y aqui se corrigen
        // los puntos que el mod guarda (punta, caida...), que si no se quedaban atras y el arma se iba lejisimos.
        private static Transform Mundo { get { return FloatingOriginManager.instance != null ? FloatingOriginManager.instance.transform : null; } }
        private Transform marcaMundo;
        private Vector3 ultimaMarca;
        private void VigilarDesplazamiento()
        {
            Transform m = Mundo;
            if (m == null) return;
            if (marcaMundo == null || marcaMundo.parent != m)
            {
                if (marcaMundo == null) { GameObject g = new GameObject("VDM hooks marca"); marcaMundo = g.transform; }
                marcaMundo.SetParent(m, false);
                marcaMundo.localPosition = Vector3.zero;
                ultimaMarca = marcaMundo.position;
                return;
            }
            Vector3 d = marcaMundo.position - ultimaMarca;
            ultimaMarca = marcaMundo.position;
            if (d.sqrMagnitude < 1f || fase == Fase.Nada) return;
            posVuelo += d; posVuelta += d; desde += d; hasta += d; caidaPrevista += d;
            if (copia != null && copia.transform.parent == null) { copia.transform.position += d; if (fisica != null) fisica.position += d; }
            Logger.LogDebug("MUNDO: el juego ha desplazado el mundo " + d.ToString("F0") + "; el arma va con el");
        }

        private void Update()
        {
            VigilarDesplazamiento();
            // Red de seguridad: si por lo que sea el arma acaba muy lejos de ti (mas del doble de la cuerda),
            // suelta lo que llevara y vuelve a tu mano al momento, en vez de tener que arrastrarla minutos
            if (fase != Fase.Nada && copia != null && Camera.main != null && Time.time - tLanzado > 1f
                && Vector3.Distance(Ojos(Camera.main.transform), copia.transform.position) > Alcance * 2f)
                Soltar("el arma ha quedado demasiado lejos (" + Vector3.Distance(Ojos(Camera.main.transform), copia.transform.position).ToString("F0") + " m): vuelve a tu mano");
            if (teclaLocalizar != null && teclaLocalizar.Value != KeyCode.None && Input.GetKeyDown(teclaLocalizar.Value)) Localizar();

            // Las tiendas se recolocan en vivo si cambias los valores en F1
            foreach (Arma a in Armas)
            {
                if (a.Puesto == null) continue;
                a.Puesto.transform.localPosition = new Vector3(a.TiendaX.Value, a.TiendaY.Value, a.TiendaZ.Value);
                a.Puesto.transform.localRotation = Quaternion.Euler(a.TiendaInclinacion.Value, a.TiendaGiro.Value, a.TiendaVuelta.Value);
            }

            if (fase != Fase.Nada) ActualizarVuelo();
            RevisarHuecos();
            RevisarPuntoMira();
            CargaConTeclaDelJuego();
            DibujarTrayectoria();
        }

        // ---------------- Punto de mira ----------------
        // Con un objeto de lanzar en la mano sale una cruz pequeña en el centro: blanca normalmente,
        // verde si al lanzar ahora engancharías algo. Se comprueba 10 veces por segundo (no en cada fotograma)
        // y sin crear basura: el buffer de golpes se reutiliza.
        public static GarfioItem EnMano;
        public static float VistoEnMano = -10f;
        private static readonly RaycastHit[] golpesMira = new RaycastHit[32];
        private float proximaMira;
        private bool miraVerde;
        private static readonly Color colorBlanco = new Color(1f, 1f, 1f, 0.85f), colorVerde = new Color(0.35f, 1f, 0.35f, 0.95f), colorSombra = new Color(0f, 0f, 0f, 0.5f);

        private bool ConMira() { return (PuntoMira == null || PuntoMira.Value) && EnMano != null && EnMano.held != null && Time.time - VistoEnMano < 0.25f && fase == Fase.Nada; }

        private void RevisarPuntoMira()
        {
            if (!ConMira()) { miraVerde = false; return; }
            if (Time.time < proximaMira) return;
            proximaMira = Time.time + 0.1f;
            miraVerde = false;
            Camera cam = Camera.main;
            if (cam == null) return;
            Transform c = cam.transform;
            int n = Physics.RaycastNonAlloc(c.position, c.forward, golpesMira, Alcance, ~0, QueryTriggerInteraction.Ignore);
            // el golpe mas cercano que cuenta (igual que al lanzar)
            float mejor = float.MaxValue; int cual = -1;
            for (int i = 0; i < n; i++)
            {
                RaycastHit g = golpesMira[i];
                if (g.distance < 1.2f || g.distance >= mejor) continue;
                if (g.collider.transform.IsChildOf(EnMano.transform)) continue;
                if (EnMano.itemRigidbodyC != null && g.collider.transform.IsChildOf(EnMano.itemRigidbodyC.transform)) continue;
                mejor = g.distance; cual = i;
            }
            // (si no toca nada, aun puede valer la ayuda al apuntar)
            if (ModoVuelo.Value != "Classic" && EnMano.Datos != null)
            {
                // Vuelo con caida: verde si el arco engancharia algo, o si la ayuda puede calcular el tiro hasta algo
                Vector3 salida = ModoVuelo.Value == "Aimed flight"
                    ? TiroHasta(Mano(c), DestinoMira(c, EnMano, EnMano.Datos), EnMano.Datos.Vel, Gravedad())
                    : c.forward * Velocidad(EnMano.Datos, CargaMira >= 0f ? CargaMira : 1f) + VelocidadBarco();
                miraVerde = ArcoEngancha(c, EnMano, salida);
                if (!miraVerde && AyudaApuntar.Value && ModoVuelo.Value == "Realistic")
                {
                    Vector3 p, d;
                    ShipItem a = Asistir(c, EnMano, out p);
                    miraVerde = a != null && ResolverTiro(Mano(c), p, Velocidad(EnMano.Datos, CargaMira >= 0f ? CargaMira : 1f), Gravedad(), out d);
                }
                return;
            }
            if (cual >= 0)
            {
                ShipItem item = ItemDe(golpesMira[cual].collider);
                miraVerde = item != null && item != EnMano && Valido(item) == null;
            }
            if (!miraVerde) { Vector3 p; miraVerde = Asistir(c, EnMano, out p) != null; }
        }

        // ---------------- Ayuda al apuntar ----------------
        // Busca, alrededor de la linea de la mira, el objeto que se pueda traer mas cerca de ella.
        // Tolerancia: 25 cm de cerca y algo mas de lejos (60 cm a 35 m). Tiene que verse (nada en medio).
        // Sin basura: los buffers se reutilizan y no se recorre todo el mundo.
        private static readonly Collider[] cercanos = new Collider[64];
        private static readonly RaycastHit[] vista = new RaycastHit[16];

        private static ShipItem ItemDe(Collider col)
        {
            if (col == null) return null;
            ShipItem it = col.GetComponentInParent<ShipItem>();
            if (it != null) return it;
            ItemRigidbody ir = col.GetComponentInParent<ItemRigidbody>();
            return ir != null ? ir.GetShipItem() : null;
        }

        private ShipItem Asistir(Transform c, GarfioItem propio, out Vector3 punto)
        {
            punto = Vector3.zero;
            if (AyudaApuntar != null && !AyudaApuntar.Value) return null;   // desactivada en F1
            Vector3 o = c.position, f = c.forward;
            int n = Physics.OverlapCapsuleNonAlloc(o + f * 1.2f, o + f * Alcance, 0.7f, cercanos, ~0, QueryTriggerInteraction.Ignore);
            ShipItem mejor = null;
            float mejorLado = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                Collider col = cercanos[i];
                ShipItem it = ItemDe(col);
                if (it == null || it == propio || it == mejor) continue;
                if (propio != null && propio.itemRigidbodyC != null && col.transform.IsChildOf(propio.itemRigidbodyC.transform)) continue;
                Bounds b = col.bounds;
                float a = Vector3.Dot(b.center - o, f);
                if (a < 1.2f || a > Alcance) continue;
                Vector3 enRayo = o + f * a;
                Vector3 p = b.ClosestPoint(enRayo);
                float lado = Vector3.Distance(p, enRayo);
                if (lado > 0.25f + 0.01f * a || lado >= mejorLado) continue;
                if (Valido(it) != null || !Visible(o, p, it, propio)) continue;
                mejor = it; mejorLado = lado; punto = p;
            }
            return mejor;
        }

        // Nada se interpone entre los ojos y el punto (lo que esta a menos de 1,2 m no cuenta: tu cuerpo y tu mano)
        private static bool Visible(Vector3 o, Vector3 p, ShipItem it, GarfioItem propio)
        {
            Vector3 d = p - o;
            float dist = d.magnitude - 0.15f;
            if (dist <= 1.2f) return true;
            int m = Physics.RaycastNonAlloc(o, d / d.magnitude, vista, dist, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < m; i++)
            {
                if (vista[i].distance < 1.2f) continue;
                ShipItem otro = ItemDe(vista[i].collider);
                if (otro == it || (otro != null && otro == propio)) continue;
                return false;
            }
            return true;
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || !ConMira()) return;
            float e = Mathf.Max(1f, Screen.height / 1080f);
            float largo = 7f * e, hueco = 3f * e, grosor = Mathf.Round(2f * e);
            float cx = Screen.width / 2f, cy = Screen.height / 2f;
            Color antes = GUI.color;
            GUI.color = colorSombra; Cruz(cx + 1f, cy + 1f, largo, hueco, grosor);
            GUI.color = miraVerde ? colorVerde : colorBlanco; Cruz(cx, cy, largo, hueco, grosor);
            if (CargaMira >= 0f)
            {
                // barrita de fuerza debajo de la mira mientras cargas (modo Realistic)
                float w = 44f * e, h = Mathf.Max(2f, 3f * e), y = cy + hueco + largo + 6f * e;
                GUI.color = colorSombra; GUI.DrawTexture(new Rect(cx - w / 2f, y, w, h), Texture2D.whiteTexture);
                GUI.color = Color.Lerp(colorBlanco, colorVerde, CargaMira); GUI.DrawTexture(new Rect(cx - w / 2f, y, w * CargaMira, h), Texture2D.whiteTexture);
            }
            GUI.color = antes;
        }

        private static void Cruz(float cx, float cy, float largo, float hueco, float grosor)
        {
            Texture2D t = Texture2D.whiteTexture;
            float m = grosor / 2f;
            GUI.DrawTexture(new Rect(cx - hueco - largo, cy - m, largo, grosor), t);   // izquierda
            GUI.DrawTexture(new Rect(cx + hueco, cy - m, largo, grosor), t);           // derecha
            GUI.DrawTexture(new Rect(cx - m, cy - hueco - largo, grosor, largo), t);   // arriba
            GUI.DrawTexture(new Rect(cx - m, cy + hueco, grosor, largo), t);           // abajo
        }

        private void Localizar()
        {
            Camera cam = Camera.main;
            RaycastHit g;
            if (cam != null && Physics.Raycast(cam.transform.position, cam.transform.forward, out g, 20f, ~0, QueryTriggerInteraction.Ignore))
            {
                Transform raiz = g.transform.root;
                Vector3 l = raiz.InverseTransformPoint(g.point);
                Logger.LogDebug("LOCALIZAR: escena '" + raiz.gameObject.scene.name + "', raiz '" + raiz.name + "', objeto '" + g.transform.name +
                    "', punto respecto a la raiz (" + l.x.ToString("F3") + ", " + l.y.ToString("F3") + ", " + l.z.ToString("F3") + ")");
            }
        }

        // Dónde agarras la cuerda: un poco por debajo y delante de los ojos
        private static Vector3 Mano(Transform cam)
        {
            return Ojos(cam) + cam.forward * 0.4f - cam.up * 0.3f + cam.right * 0.2f;
        }

        // Dónde están de verdad los ojos del jugador. En primera persona es la cámara, pero en tercera persona
        // (mod Sailwind Player Model) la cámara se va detrás del jugador y la cuerda tiraba hacia ella.
        // Entonces se usa la cabeza del jugador (lo alto de su cápsula); la dirección sigue siendo la de la cámara.
        private static Vector3 Ojos(Transform cam)
        {
            CharacterController cc = Refs.charController;
            if (cc == null) return cam.position;
            // OJO: en un barco el cuerpo "de verdad" (cc) camina por una copia invisible del barco, lejos de aqui.
            // El que se ve, el espejo (observerMirror), copia su posicion sobre el barco de verdad: hay que usar ese.
            Transform cuerpo = Refs.observerMirror != null ? Refs.observerMirror.transform : cc.transform;
            Vector3 cabeza = cuerpo.TransformPoint(cc.center + Vector3.up * (cc.height * 0.5f - 0.15f));
            return Vector3.Distance(cabeza, cam.position) > 0.8f ? cabeza : cam.position;
        }

        // ---------------- Lanzar ----------------

        // La llama el hacha cuando pulsas R con ella en la mano
        // ---------------- Trayectoria (modo con carga) ----------------
        // Mientras cargas, una linea de puntos dibuja por donde va a ir el arma y un circulo donde caera.
        // Verde si va a enganchar algo. Mas carga = mas lejos.
        private LineRenderer linea, circulo;
        private Vector3 caidaPrevista;
        private readonly Vector3[] puntosArco = new Vector3[160];
        private readonly Vector3[] puntosCirculo = new Vector3[25];

        private LineRenderer NuevaLinea(string nombre, float ancho)
        {
            GameObject go = new GameObject(nombre);
            DontDestroyOnLoad(go);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            lr.material = new Material(sh);
            lr.widthMultiplier = ancho;
            lr.useWorldSpace = true;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            return lr;
        }

        private void DibujarTrayectoria()
        {
            string modo = ModoTrayectoria != null ? ModoTrayectoria.Value : "Arc";
            bool ver = modo != "Off" && CargaMira >= 0f && EnMano != null && EnMano.held != null && EnMano.Datos != null && fase == Fase.Nada;
            if (!ver) { if (linea != null) linea.enabled = false; if (circulo != null) circulo.enabled = false; return; }
            if (linea == null) linea = NuevaLinea("trayectoria", 0.025f);
            if (circulo == null) circulo = NuevaLinea("caida", 0.03f);
            Camera cam = Camera.main;
            if (cam == null) return;
            Transform c = cam.transform;
            Vector3 p = Mano(c), inicioP = p, vel = c.forward * Velocidad(EnMano.Datos, CargaMira) + VelocidadBarco();
            int k = 0; puntosArco[k++] = p;
            float marAqui = AlturaMar(caidaPrevista);   // la altura del mar donde caia la vez anterior
            bool verde = false, agua = false; Vector3 normal = Vector3.up;
            const float dt = 0.03f;
            for (int paso = 0; paso < puntosArco.Length - 1; paso++)
            {
                vel += Vector3.down * 9.81f * dt;
                Vector3 q = p + vel * dt;
                if (Vector3.Distance(inicioP, q) >= Alcance) { vel.x = 0f; vel.z = 0f; q = new Vector3(p.x, q.y, p.z); }   // cuerda tensa
                Vector3 d = q - p; float l = d.magnitude;
                if (l > 0.0001f)
                {
                    int n = Physics.SphereCastNonAlloc(p, 0.06f, d / l, golpesSim, l, ~0, QueryTriggerInteraction.Ignore);
                    float mejor = float.MaxValue; int cual = -1;
                    for (int i = 0; i < n; i++)
                    {
                        RaycastHit h = golpesSim[i];
                        if (h.collider == null || h.distance >= mejor || (h.distance == 0f && h.point == Vector3.zero) || EsJugador(h.collider)) continue;
                        if (h.collider.transform.IsChildOf(EnMano.transform) || (EnMano.itemRigidbodyC != null && h.collider.transform.IsChildOf(EnMano.itemRigidbodyC.transform))) continue;
                        mejor = h.distance; cual = i;
                    }
                    // tu propio barco (sus piezas solidas estan en la copia invisible): el arco tambien se para en el
                    float dB; Vector3 pB, nB; Transform tB; string nomB;
                    bool barco = GolpeEnMiBarco(p, d / l, l, 0.06f, mejor, out dB, out pB, out nB, out tB, out nomB);
                    if (barco) { mejor = dB; cual = -1; }
                    // el gancho tiene su tamano: algo que se pueda traer a ~25 cm del camino tambien cuenta
                    float hastaObst = (cual >= 0 || barco) ? mejor : l;
                    int m2 = Physics.SphereCastNonAlloc(p, 0.25f, d / l, golpesVuelo, hastaObst, ~0, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < m2; i++)
                    {
                        RaycastHit h2 = golpesVuelo[i];
                        if (h2.collider == null || (h2.distance == 0f && h2.point == Vector3.zero) || EsJugador(h2.collider)) continue;
                        ShipItem it2 = ItemDe(h2.collider);
                        if (it2 == null || it2 == EnMano || Valido(it2) != null) continue;
                        verde = true; q = p + d / l * h2.distance; normal = Vector3.up;
                        break;
                    }
                    if (verde) { puntosArco[k++] = q; break; }
                    if (barco) { q = pB; normal = nB; puntosArco[k++] = q; break; }
                    if (cual >= 0)
                    {
                        RaycastHit h = golpesSim[cual];
                        q = h.point; normal = h.normal;
                        ShipItem it = ItemDe(h.collider);
                        verde = it != null && it != EnMano && Valido(it) == null;
                        puntosArco[k++] = q;
                        break;
                    }
                }
                if (q.y <= marAqui) { q.y = marAqui; agua = true; puntosArco[k++] = q; break; }
                puntosArco[k++] = q;
                p = q;
            }
            if (!verde && k > 0 && AlgoCerca(puntosArco[k - 1], 0.7f, EnMano) != null) verde = true;   // cae junto a algo: lo engancha
            Color col = verde ? new Color(0.35f, 1f, 0.35f, 0.9f) : new Color(1f, 1f, 1f, 0.75f);
            linea.startColor = col; linea.endColor = new Color(col.r, col.g, col.b, 0.35f);
            linea.positionCount = k;
            linea.SetPositions(puntosArco);
            linea.enabled = modo == "Arc";   // "Landing spot": solo el circulo, mas pequeno
            float radio = modo == "Arc" ? 0.7f : 0.25f;
            // circulo donde cae, tumbado sobre el suelo, el agua o lo que toque
            Vector3 fin = puntosArco[k - 1];
            caidaPrevista = fin;
            if (agua) normal = Vector3.up;
            Vector3 a = Vector3.Cross(normal, Vector3.forward); if (a.sqrMagnitude < 0.01f) a = Vector3.Cross(normal, Vector3.right);
            a.Normalize(); Vector3 b = Vector3.Cross(normal, a);
            for (int i = 0; i < puntosCirculo.Length; i++)
            {
                float ang = i * Mathf.PI * 2f / (puntosCirculo.Length - 1);
                puntosCirculo[i] = fin + normal * 0.03f + (a * Mathf.Cos(ang) + b * Mathf.Sin(ang)) * radio;   // del tamano de lo que alcanza a enganchar
            }
            circulo.startColor = col; circulo.endColor = col;
            circulo.positionCount = puntosCirculo.Length;
            circulo.SetPositions(puntosCirculo);
            circulo.enabled = true;
        }

        // Modo Realistic: la fuerza del lanzamiento depende de cuanto mantienes la tecla (0 a 1)
        public static bool CargaLanzamiento() { return ModoVuelo != null && ModoVuelo.Value == "Charged"; }
        public static bool TirandoCuerda;   // modo con carga: mantienes R para arrastrar la cuerda
        public static float CargaMira = -1f;   // carga mientras mantienes la tecla (-1 = no cargando)
        private float fuerza = 1f;
        public bool Volando() { return fase != Fase.Nada; }
        private ShipItem recienSoltado;   // lo que has soltado en este lanzamiento (no se vuelve a enganchar)
        public GarfioItem Lanzadora { get { return lanzadora; } }
        // Lo que traes (o el arma, si no trae nada) ya esta a tu lado: entonces "soltar" hace lo de siempre
        // (el arma al inventario y lo que traia a tus manos, como la tecla F del README)
        public bool AMano()
        {
            Camera cam = Camera.main;
            if (cam == null) return true;
            Vector3 ojos = Ojos(cam.transform);
            if (fase == Fase.Clavada && objetivo != null) return Vector3.Distance(ojos, objetivo.transform.position) < 3.5f;
            return copia == null || Vector3.Distance(ojos, copia.transform.position) < 3.5f;
        }
        private static float Velocidad(Arma a, float f) { return a.Vel * Mathf.Lerp(0.35f, 1.15f, f); }
        public void LanzarConFuerza(GarfioItem hacha, float f)
        {
            recienSoltado = null;
            if (fase != Fase.Nada) return;
            fuerza = Mathf.Clamp01(f);
            Lanzar(hacha);
            fuerza = 1f;
        }

        public void PulsarUsar(GarfioItem hacha)
        {
            if (fase == Fase.Nada) Lanzar(hacha);
            else Soltar("soltado con R");
        }

        private void Lanzar(GarfioItem hacha)
        {
            Camera cam = Camera.main;
            Arma elegida = hacha.Datos;
            if (cam == null || elegida == null || elegida.Vuelo == null) return;
            Transform c = cam.transform;

            objetivo = null;
            cuerpo = null;
            pescar = false;
            clasico = ModoVuelo.Value == "Classic";
            Vector3 punto = Vector3.zero;
            if (clasico)
            {
                // CLASICO: el objetivo se elige al lanzar (lo que hay en la mira) y el arma va directa a el
                punto = c.position + c.forward * Alcance;

            float primerGolpe = float.MaxValue;
            RaycastHit[] golpes = Physics.RaycastAll(c.position, c.forward, Alcance, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(golpes, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit g in golpes)
            {
                if (g.distance < 1.2f) continue;   // tu cuerpo o lo que llevas en la mano
                ShipItem item = Buscar(g.collider);
                if (item == hacha || g.collider.transform.IsChildOf(hacha.transform)) continue;   // el propio arpón (es largo)
                punto = g.point;
                primerGolpe = g.distance;
                string motivo = Valido(item);
                Logger.LogDebug("HACHA: toca '" + g.collider.name + "' a " + g.distance.ToString("F1") + " m" + (motivo != null ? " (" + motivo + ")" : ""));
                if (motivo == null)
                {
                    objetivo = item;
                    cuerpo = item.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
                    golpeLocal = item.transform.InverseTransformPoint(g.point);
                }
                break;
            }

            // Ayuda al apuntar: si la linea del centro no engancha nada, vale algo que se pueda traer muy cerca de ella
            if (objetivo == null)
            {
                Vector3 pa;
                ShipItem asistido = Asistir(c, hacha, out pa);
                if (asistido != null)
                {
                    objetivo = asistido;
                    cuerpo = asistido.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
                    golpeLocal = asistido.transform.InverseTransformPoint(pa);
                    punto = pa;
                    Logger.LogDebug("HACHA: ayuda al apuntar: '" + asistido.name + "'");
                }
            }

            // El arpón que no da a nada y cae al mar: a veces sale con un pez
            if (!elegida.Gira && objetivo == null && c.forward.y < -0.02f)
            {
                float dAgua = (NivelMar - c.position.y) / c.forward.y;
                if (dAgua > 1.5f && dAgua <= Alcance && dAgua < primerGolpe + 0.3f)
                {
                    punto = c.position + c.forward * dAgua;
                    float dado = Random.value * 100f;
                    pescar = dado < ProbPesca.Value;
                    Logger.LogDebug("ARPON: cae al mar a " + dAgua.ToString("F1") + " m" + (pescar ? " ... y hay pez!" : " (sin pez)"));
                }
            }

            }

            arma = elegida;
            lanzadora = hacha;
            PararRueda();
            lanzadora.Esconder(true);
            tLanzado = Time.time;
            copia = Instantiate(elegida.Vuelo);
            copia.transform.position = Mano(c);   // nace en tu mano, no en el punto cero del mapa
            if (Mundo != null) copia.transform.SetParent(Mundo, true);   // se mueve con el mundo cuando el juego lo desplaza
            foreach (Collider col in copia.GetComponentsInChildren<Collider>()) Destroy(col);
            // Vuelo de verdad: sale de la mano en la direccion de la mira (paralela a ella), con la velocidad
            // del barco en el que vas, y cae un poco (un tercio de la gravedad). Engancha lo que toque por el camino.
            if (clasico)
            {
                arrastrando = false;
                desde = Mano(c);
                hasta = punto;
                tVuelo = 0f;
                durVuelo = Mathf.Max(0.2f, Vector3.Distance(desde, hasta) / elegida.Vel);
                vueltas = Mathf.Max(1f, Mathf.Round(durVuelo * 2.5f));   // vueltas completas: acaba con la hoja delante
                giro = 0f;
                fase = Fase.Volando;
                return;
            }
            gravedad = Gravedad();
            posVuelo = Mano(c);
            arrastrando = false;
            if (ModoVuelo.Value == "Aimed flight")
            {
                // Va a donde miras, en parabola (como un lanzamiento de verdad). Por el camino engancha lo que toque.
                velVuelo = TiroHasta(posVuelo, DestinoMira(c, hacha, elegida), elegida.Vel, gravedad);
                Logger.LogDebug(arma.Clave.ToUpper() + ": lanzada en parabola");
            }
            else velVuelo = c.forward * Velocidad(elegida, fuerza) + VelocidadBarco();
            // Realistic con ayuda al apuntar: si hay algo que se pueda traer cerca de la mira, lanza con el angulo justo
            // para que la caida lo lleve hasta alli
            if (AyudaApuntar.Value && ModoVuelo.Value == "Realistic")
            {
                Vector3 pa, dirTiro;
                ShipItem asistido = Asistir(c, hacha, out pa);
                if (asistido != null && ResolverTiro(posVuelo, pa, Velocidad(elegida, fuerza), gravedad, out dirTiro))
                {
                    velVuelo = dirTiro * Velocidad(elegida, fuerza) + VelocidadBarco();
                    Logger.LogDebug(arma.Clave.ToUpper() + ": ayuda al apuntar, tiro calculado a '" + asistido.name + "'");
                }
            }
            recorrido = 0f;
            tVuelo = 0f;
            giro = 0f;
            fase = Fase.Volando;
            Logger.LogDebug(arma.Clave.ToUpper() + ": lanzada");
        }

        // Devuelve null si se puede traer, o el motivo por el que no
        private string Valido(ShipItem item)
        {
            if (item == null) return "no se puede traer";
            if (!item.sold) return "es de una tienda";
            if (item.held != null || item.itemRigidbodyC == null) return "no se puede mover ahora";
            Rigidbody rb = item.itemRigidbodyC.GetComponent<Rigidbody>();
            if (rb == null || (rb.isKinematic && !Dormido(item))) return "esta fijo";
            if (Vector3.Distance(item.transform.position, rb.position) > 1f) return "ya va dentro de un barco";
            return null;
        }

        // El juego "congela" los objetos que llevan un rato quietos en el suelo (para ahorrar calculos).
        // Eso no es estar fijo de verdad: si no esta clavado, colgado ni guardado, se puede traer.
        private static bool Dormido(ShipItem item)
        {
            ItemRigidbody ir = item.itemRigidbodyC;
            return ir != null && !ir.attached && !item.nailed && ir.GetCurrentBox() == null && ir.GetCurrentInventorySlot() == null;
        }

        private static MethodInfo despertarMetodo;
        // Lo despierta igual que hace el juego al soltarlo de la mano, para que vuelva a tener fisica
        private static void Despertar(Rigidbody rb)
        {
            if (rb == null || !rb.isKinematic) return;
            ItemRigidbody ir = rb.GetComponent<ItemRigidbody>();
            if (ir == null) return;
            if (despertarMetodo == null) despertarMetodo = typeof(ItemRigidbody).GetMethod("SetDynamicColTimer", BindingFlags.NonPublic | BindingFlags.Instance);
            if (despertarMetodo != null) despertarMetodo.Invoke(ir, null);
            rb.isKinematic = false;
            rb.WakeUp();
        }

        private ShipItem Buscar(Collider c)
        {
            ShipItem item = c.GetComponentInParent<ShipItem>();
            if (item != null) return item;
            ItemRigidbody ir = c.GetComponentInParent<ItemRigidbody>();   // la parte fisica sabe de que objeto es (rapido)
            if (ir != null && ir.GetShipItem() != null) return ir.GetShipItem();
            foreach (ShipItem s in FindObjectsOfType<ShipItem>())
            {
                if (s.itemRigidbodyC == null) continue;
                Transform t = s.itemRigidbodyC.transform;
                if (c.transform == t || c.transform.IsChildOf(t)) return s;
            }
            return null;
        }

        private void ActualizarVuelo()
        {
            Camera cam = Camera.main;
            if (cam == null || (copia == null && fase != Fase.Clavada)) { Soltar("se ha perdido el hacha"); return; }
            if (lanzadora == null || lanzadora.held == null)
            {
                // Has pulsado F para coger lo que traías (el juego suelta lo que llevas en la mano):
                // guardamos el hacha y te damos el objeto
                GarfioItem h = lanzadora;
                ShipItem traido = fase == Fase.Clavada ? objetivo : null;
                Soltar("has soltado el hacha (" + (Time.time - tLanzado).ToString("F2") + " s despues de lanzarla, fase " + fase + ")");
                if (h != null) StartCoroutine(GuardarYCoger(h, traido));
                return;
            }
            Transform c = cam.transform;

            if (fase == Fase.Pescando) { DibujarCuerda(c); return; }

            if (fase == Fase.Volando && !clasico) { Volar(c); if (fase == Fase.Volando) { DibujarCuerda(c); return; } }
            if (fase == Fase.Volviendo && fisica != null) { DibujarCuerda(c); return; }
            if (fase == Fase.Volviendo) { Arrastrar(c); if (fase == Fase.Volviendo) DibujarCuerda(c); return; }
            if (fase == Fase.Volando || fase == Fase.Volviendo)
            {
                // Si va a por un objeto, el destino sigue al objeto (se mueve con las olas)
                if (fase == Fase.Volando && objetivo != null) hasta = objetivo.transform.TransformPoint(golpeLocal);
                if (fase == Fase.Volviendo) hasta = Mano(c);

                tVuelo += Time.deltaTime;
                float t = Mathf.Clamp01(tVuelo / durVuelo);
                Vector3 p = Vector3.Lerp(desde, hasta, t);
                p += Vector3.up * Mathf.Sin(t * Mathf.PI) * Vector3.Distance(desde, hasta) * 0.08f;   // un poco de arco
                Vector3 dir = (hasta - desde);
                if (dir.sqrMagnitude < 0.0001f) dir = c.forward;

                Quaternion rot;
                if (arma.Gira)
                {
                    // El hacha da vueltas sobre sí misma y termina justo con el filo por delante
                    Vector3 ejeGiro = Vector3.Cross(arma.HojaDir, arma.MangoDir).normalized;
                    float angulo = fase == Fase.Volando ? (1f - t) * vueltas * 360f : (giro -= Time.deltaTime * 720f);   // gira hacia delante (la hoja pasa por arriba hacia el objetivo)
                    rot = GiroClavada(arma, dir.normalized) * Quaternion.AngleAxis(angulo, ejeGiro);
                }
                else
                {
                    // El arpón va de punta; al volver, la cuerda tira de la argolla y viene de culo
                    rot = GiroClavada(arma, fase == Fase.Volando ? dir.normalized : -dir.normalized);
                }
                copia.transform.rotation = rot;
                // El filo (o la punta) va por la trayectoria y se mete un poco al clavarse
                copia.transform.position = p - rot * arma.FiloLocal + dir.normalized * (fase == Fase.Volando ? arma.Hundir : 0f);

                if (t >= 1f)
                {
                    if (fase == Fase.Volviendo) { Soltar("ha vuelto"); return; }
                    if (objetivo != null && cuerpo != null)
                    {
                        // Se clava: desde ahora va pegada al objeto
                        copia.transform.SetParent(objetivo.transform, true);
                        largo = Vector3.Distance(Mano(c), objetivo.transform.position);
                        inicio = Time.time;
                        fase = Fase.Clavada;
                        Logger.LogDebug(arma.Clave.ToUpper() + ": clavada en '" + objetivo.name + "'");
                    }
                    else if (pescar && SacarPez(copia.transform.TransformPoint(arma.FiloLocal)))
                    {
                        fase = Fase.Pescando;   // espera a que el pez esté listo para tirar de él
                    }
                    else
                    {
                        // Ha fallado: vuelve a tu mano
                        desde = copia.transform.position;
                        tVuelo = 0f;
                        durVuelo = Mathf.Max(0.3f, Vector3.Distance(desde, Mano(c)) / arma.Vel * 1.5f);
                        fase = Fase.Volviendo;
                    }
                }
            }
            if (fase == Fase.Clavada && !arma.Gira && copia != null && objetivo != null) ColocarArponClavado(c);
            DibujarCuerda(c);
        }

        private static float Gravedad() { return 9.81f; }
        private const float FondoAgua = 1.6f;   // el arma sigue bajo el agua hasta 1,6 m: engancha lo hundido hasta ~1 m (con olas)

        // El cuerpo del jugador (el que lanza): no es un obstaculo
        private static bool EsJugador(Collider col)
        {
            if (col == null) return false;
            if (col is CharacterController || col.GetComponentInParent<CharacterController>() != null) return true;
            Transform r = col.transform.root;
            return r != null && r.name.StartsWith("OVRPlayerController");
        }
        private bool arrastrando;      // vuelve arrastrado por la cuerda
        private Vector3 posVuelta;
        private float velVueltaY;

        // Aimed flight: el punto al que miras (lo primero que toca la mira, el agua o el final de la cuerda).
        // Con la ayuda al apuntar, lo que se pueda traer cerca de la mira.
        private Vector3 DestinoMira(Transform c, GarfioItem propio, Arma a)
        {
            if (AyudaApuntar.Value) { Vector3 pa; if (Asistir(c, propio, out pa) != null) return pa; }
            int n = Physics.RaycastNonAlloc(c.position, c.forward, golpesSim, Alcance, ~0, QueryTriggerInteraction.Ignore);
            float mejor = Alcance;
            for (int i = 0; i < n; i++)
            {
                RaycastHit h = golpesSim[i];
                if (h.distance < 1.2f || h.distance >= mejor || h.collider == null || EsJugador(h.collider)) continue;
                if (propio != null && (h.collider.transform.IsChildOf(propio.transform) || (propio.itemRigidbodyC != null && h.collider.transform.IsChildOf(propio.itemRigidbodyC.transform)))) continue;
                mejor = h.distance;
            }
            // si miras al agua sin dar en nada, el destino es bajo la superficie (asi alcanza lo hundido)
            if (c.forward.y < -0.01f) { float dAgua = (NivelMar - FondoAgua - c.position.y) / c.forward.y; if (dAgua > 1.2f && dAgua < mejor) mejor = dAgua; }
            return c.position + c.forward * mejor;
        }

        // Velocidad de salida para llegar a "a" en parabola: tarda lo que tardaria a su velocidad en linea recta
        private static Vector3 TiroHasta(Vector3 de, Vector3 a, float v, float g)
        {
            Vector3 d = a - de;
            float t = Mathf.Max(0.15f, d.magnitude / v);
            return d / t + Vector3.up * (0.5f * g * t);
        }

        // Angulo de tiro (el bajo) para llegar de "de" a "a" con esa velocidad y esa gravedad. false si no llega.
        private static bool ResolverTiro(Vector3 de, Vector3 a, float v, float g, out Vector3 dir)
        {
            dir = Vector3.zero;
            Vector3 d = a - de;
            Vector3 llano = new Vector3(d.x, 0f, d.z);
            float x = llano.magnitude, y = d.y;
            if (x < 0.01f) { dir = d.normalized; return true; }
            float v2 = v * v, disc = v2 * v2 - g * (g * x * x + 2f * y * v2);
            if (disc < 0f) return false;
            float ang = Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (g * x));
            dir = llano / x * Mathf.Cos(ang) + Vector3.up * Mathf.Sin(ang);
            return true;
        }

        // Simula el vuelo (con su caida) y dice si engancharia algo: para el punto de mira
        private static readonly RaycastHit[] golpesSim = new RaycastHit[16];
        private bool ArcoEngancha(Transform c, GarfioItem propio, Vector3 vel)
        {
            float g = Gravedad();
            Vector3 p = Mano(c);
            float hecho = 0f;
            for (int k = 0; k < 40 && hecho < Alcance; k++)
            {
                const float dt = 0.06f;
                Vector3 q = p + vel * dt; vel += Vector3.down * g * dt;
                Vector3 paso = q - p; float l = paso.magnitude;
                int n = Physics.SphereCastNonAlloc(p, 0.06f, paso / l, golpesSim, l, ~0, QueryTriggerInteraction.Ignore);
                float mejor = float.MaxValue; Collider col = null;
                for (int i = 0; i < n; i++)
                {
                    RaycastHit h = golpesSim[i];
                    if (h.collider == null || h.distance >= mejor || (h.distance == 0f && h.point == Vector3.zero) || EsJugador(h.collider)) continue;
                    if (propio != null && (h.collider.transform.IsChildOf(propio.transform) || (propio.itemRigidbodyC != null && h.collider.transform.IsChildOf(propio.itemRigidbodyC.transform)))) continue;
                    mejor = h.distance; col = h.collider;
                }
                if (col != null) { ShipItem it = ItemDe(col); return it != null && it != propio && Valido(it) == null; }
                if (q.y <= NivelMar - FondoAgua) return false;
                p = q; hecho += l;
            }
            return false;
        }

        // La velocidad del barco en el que vas (para que lo lanzado no se quede atras si navegas)
        private static Vector3 VelocidadBarco()
        {
            if (GameState.currentBoat == null) return Vector3.zero;
            Rigidbody rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            return rb != null ? rb.velocity : Vector3.zero;
        }

        // Un paso del vuelo: mueve la punta, la hace caer un poco y mira si toca algo en el camino
        private void Volar(Transform c)
        {
            float dt = Time.deltaTime;
            tVuelo += dt;
            Vector3 antes = posVuelo;
            velVuelo += Vector3.down * gravedad * dt;
            Vector3 despues = antes + velVuelo * dt;
            // Modo con carga: si la cuerda llega al final, se tensa: deja de avanzar y cae
            if (CargaLanzamiento() && Vector3.Distance(Mano(c), despues) >= Alcance)
            {
                velVuelo.x = 0f; velVuelo.z = 0f;
                despues = new Vector3(antes.x, despues.y, antes.z);
            }
            Vector3 paso = despues - antes;
            float largoPaso = paso.magnitude;
            Vector3 dir = largoPaso > 0.0001f ? paso / largoPaso : c.forward;

            // 1) ¿Toca algo? (una bola pequena a lo largo del paso: no atraviesa cabos ni bordes finos)
            int n = largoPaso > 0.0001f ? Physics.SphereCastNonAlloc(antes, 0.06f, dir, golpesVuelo, largoPaso, ~0, QueryTriggerInteraction.Ignore) : 0;
            float mejor = float.MaxValue; int cual = -1;
            for (int i = 0; i < n; i++)
            {
                RaycastHit g = golpesVuelo[i];
                if (g.distance >= mejor || g.collider == null) continue;
                if (lanzadora != null && (g.collider.transform.IsChildOf(lanzadora.transform) || (lanzadora.itemRigidbodyC != null && g.collider.transform.IsChildOf(lanzadora.itemRigidbodyC.transform)))) continue;
                if (g.distance == 0f && g.point == Vector3.zero) continue;   // empezaba dentro (tu cuerpo, tu mano)
                if (EsJugador(g.collider)) continue;
                mejor = g.distance; cual = i;
            }
            // 1b) Tu propio barco (sus piezas solidas estan en la copia invisible)
            float dBarco; Vector3 pBarco, nBarco; Transform piezaBarco; string nomBarco;
            bool golpeBarco = GolpeEnMiBarco(antes, dir, largoPaso, 0.06f, mejor, out dBarco, out pBarco, out nBarco, out piezaBarco, out nomBarco);
            if (golpeBarco) { mejor = dBarco; cual = -3; }
            ShipItem enganchado = null; Vector3 donde = despues, normalGolpe = Vector3.up;
            // Modo con carga: el gancho tiene su tamano: engancha lo que se pueda traer a ~25 cm de su camino
            if (CargaLanzamiento() && largoPaso > 0.0001f)
            {
                int m2 = Physics.SphereCastNonAlloc(antes, 0.25f, dir, golpesSim, largoPaso, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < m2; i++)
                {
                    RaycastHit g2 = golpesSim[i];
                    if (g2.collider == null || g2.distance > mejor || (g2.distance == 0f && g2.point == Vector3.zero) || EsJugador(g2.collider)) continue;
                    ShipItem it2 = ItemDe(g2.collider);
                    if (it2 == null || it2 == lanzadora || Valido(it2) != null) continue;
                    enganchado = it2; donde = g2.point; mejor = g2.distance; cual = -2;
                }
                if (enganchado != null) Logger.LogDebug(arma.Clave.ToUpper() + ": engancha '" + enganchado.name + "' al pasar");
            }
            if (cual == -3)
            {
                donde = pBarco; normalGolpe = nBarco;
                Logger.LogDebug(arma.Clave.ToUpper() + ": toca tu barco ('" + nomBarco + "') a " + (recorrido + dBarco).ToString("F1") + " m");
            }
            if (cual >= 0)
            {
                RaycastHit g = golpesVuelo[cual];
                donde = g.point; normalGolpe = g.normal;
                ShipItem item = ItemDe(g.collider);
                string motivo = Valido(item);
                Logger.LogDebug(arma.Clave.ToUpper() + ": toca '" + g.collider.name + "' a " + (recorrido + g.distance).ToString("F1") + " m" + (motivo != null ? " (" + motivo + ")" : ""));
                if (motivo == null && item != lanzadora) enganchado = item;
            }
            // 2) Ayuda al apuntar: algo que se pueda traer muy cerca del camino
            if (enganchado == null && cual < 0 && AyudaApuntar != null && AyudaApuntar.Value && largoPaso > 0.0001f)
            {
                int m = Physics.OverlapCapsuleNonAlloc(antes, despues, 0.4f, cercanos, ~0, QueryTriggerInteraction.Ignore);
                float mejorLado = float.MaxValue;
                for (int i = 0; i < m; i++)
                {
                    ShipItem it = ItemDe(cercanos[i]);
                    if (it == null || it == lanzadora || Valido(it) != null) continue;
                    Vector3 cerca = cercanos[i].bounds.ClosestPoint(despues);
                    float lado = Vector3.Distance(cerca, despues);
                    if (lado < mejorLado) { mejorLado = lado; enganchado = it; donde = cerca; }
                }
                if (enganchado != null) { cual = 0; Logger.LogDebug(arma.Clave.ToUpper() + ": ayuda al apuntar: '" + enganchado.name + "'"); }
            }

            // Posicion y giro de lo que vuela
            Quaternion rot;
            if (arma.Gira)
            {
                Vector3 ejeGiro = Vector3.Cross(arma.HojaDir, arma.MangoDir).normalized;
                rot = GiroClavada(arma, dir) * (cual >= 0 ? Quaternion.identity : Quaternion.AngleAxis(-tVuelo * 900f, ejeGiro));   // da vueltas; al clavarse, filo delante
            }
            else rot = GiroClavada(arma, dir);
            copia.transform.rotation = rot;
            Vector3 punta = cual != -1 ? donde : despues;
            copia.transform.position = punta - rot * arma.FiloLocal + dir * (enganchado != null ? arma.Hundir : 0f);
            posVuelo = despues;
            recorrido += largoPaso;

            if (enganchado != null)
            {
                objetivo = enganchado;
                cuerpo = enganchado.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
                golpeLocal = enganchado.transform.InverseTransformPoint(donde);
                copia.transform.SetParent(objetivo.transform, true);
                largo = Vector3.Distance(Mano(c), objetivo.transform.position);
                inicio = Time.time;
                fase = Fase.Clavada;
                Logger.LogDebug(arma.Clave.ToUpper() + ": clavada en '" + objetivo.name + "'");
                return;
            }
            if (cual >= 0 || cual == -3) { if (CargaLanzamiento()) Posar(punta, false, Vector3.Reflect(velVuelo, normalGolpe) * 0.3f + normalGolpe * 0.5f); else Volver(c, punta); return; }   // ha dado en algo que no se puede traer: rebota

            // 3) Cae al mar: el arpon a veces saca un pez
            if (despues.y <= AlturaMar(despues) - FondoAgua && dir.y < 0f)
            {
                if (!arma.Gira)
                {
                    pescar = Random.value * 100f < ProbPesca.Value;
                    Logger.LogDebug("ARPON: cae al mar" + (pescar ? " ... y hay pez!" : " (sin pez)"));
                    if (pescar && SacarPez(copia.transform.TransformPoint(arma.FiloLocal))) { fase = Fase.Pescando; return; }
                }
                Logger.LogDebug(arma.Clave.ToUpper() + ": cae al agua a " + recorrido.ToString("F1") + " m");
                if (CargaLanzamiento()) Posar(punta, true, Vector3.zero); else Volver(c, punta);
                return;
            }
            // 4) Se acaba la cuerda
            if (recorrido >= (CargaLanzamiento() ? 200f : Alcance)) { Logger.LogDebug(arma.Clave.ToUpper() + ": no toca nada en " + recorrido.ToString("F1") + " m"); if (CargaLanzamiento()) Posar(punta, false, new Vector3(0f, velVuelo.y, 0f)); else Volver(c, punta); }
        }

        // Vuelta: la cuerda lo arrastra hacia ti (como al pescar, pero mas rapido). Cae, va por el agua o el suelo,
        // y al llegar cerca sube a tu mano.
        private void Arrastrar(Transform c)
        {
            if (copia == null) { Soltar("se ha perdido"); return; }
            if (!arrastrando)
            {
                arrastrando = true;
                posVuelta = copia.transform.TransformPoint(arma.FiloLocal);
                velVueltaY = Mathf.Min(0f, velVuelo.y);
                copia.transform.SetParent(Mundo, true);
            }
            float dt = Time.deltaTime;
            if (CargaLanzamiento() && (!TirandoCuerda || cayendo))
            {
                if (cayendo) { Caer(dt); copia.transform.Rotate(Vector3.right, 360f * dt, Space.Self); }   // da tumbos mientras cae
                else if (apoyo != null) posVuelta = apoyo.TransformPoint(apoyoLocal);   // va con lo que la sostiene (cubierta, muelle)
                else if (enAgua) posVuelta.y = AlturaMar(posVuelta);                     // flota: sube y baja con las olas
                copia.transform.position = posVuelta - copia.transform.rotation * arma.FiloLocal;
                return;
            }
            apoyo = null;
            Vector3 previa = posVuelta;
            Vector3 mano = Mano(c), hacia = mano - posVuelta;
            Vector3 llano = new Vector3(hacia.x, 0f, hacia.z);
            if (hacia.magnitude < 0.6f) { Soltar("ha vuelto"); return; }
            const float rapidez = 9f;
            if (llano.magnitude > 2.5f)
            {
                posVuelta += llano.normalized * Mathf.Min(rapidez * dt, llano.magnitude);
                velVueltaY -= 9.81f * dt;
                posVuelta.y += velVueltaY * dt;
                float suelo = AlturaMar(posVuelta);
                RaycastHit g;
                if (Physics.Raycast(posVuelta + Vector3.up * 1.5f, Vector3.down, out g, 3f, ~0, QueryTriggerInteraction.Ignore) && g.point.y > suelo) suelo = g.point.y;
                if (posVuelta.y < suelo + 0.03f) { posVuelta.y = suelo + 0.03f; velVueltaY = 0f; }
            }
            else posVuelta = Vector3.MoveTowards(posVuelta, mano, rapidez * dt);   // la subes a la mano
            // Al arrastrarla, si se engancha en algo que se pueda traer, lo trae (como pescar al arrastre)
            Vector3 movido = posVuelta - previa;
            if (movido.sqrMagnitude > 0.000001f)
            {
                int n = Physics.SphereCastNonAlloc(previa, 0.45f, movido.normalized, golpesVuelo, movido.magnitude, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    RaycastHit h = golpesVuelo[i];
                    if (h.collider == null || EsJugador(h.collider)) continue;
                    ShipItem it = ItemDe(h.collider);
                    if (it == null || it == lanzadora || Valido(it) != null) continue;
                    // al arrastrar solo agarran los ganchos (arabe y asiatico), y nunca lo que acabas de soltar
                    if (!(lanzadora is MikhtafItem) && !(lanzadora is KaginawaItem)) continue;
                    if (it == recienSoltado) continue;
                    objetivo = it;
                    cuerpo = it.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
                    golpeLocal = it.transform.InverseTransformPoint(posVuelta);
                    copia.transform.SetParent(objetivo.transform, true);
                    largo = Vector3.Distance(Mano(c), objetivo.transform.position);
                    inicio = Time.time;
                    fase = Fase.Clavada;
                    Logger.LogDebug(arma.Clave.ToUpper() + ": enganchada al arrastrar en '" + it.name + "'");
                    return;
                }
            }
            Vector3 dir = mano - posVuelta;
            if (dir.sqrMagnitude < 0.0001f) dir = -c.forward;
            // viene de culo, tirada por la argolla
            Quaternion rot = GiroClavada(arma, -dir.normalized);
            copia.transform.rotation = rot;
            copia.transform.position = posVuelta - rot * arma.FiloLocal;
        }

        // Modo con carga: tras tocar algo, el arma rebota un poco y cae hasta quedar en el suelo, en la cubierta o
        // flotando. Si cae sobre algo que se mueve (un barco), se queda pegada a el. Para traerla, mantienes R.
        private bool cayendo;
        private Vector3 velCaida;
        private Transform apoyo;      // donde ha quedado apoyada (se mueve con ello)
        private Vector3 apoyoLocal;
        private bool enAgua;

        private void Posar(Vector3 punta, bool agua, Vector3 vel)
        {
            // Con carga normalmente rebota con fisica de verdad. Pero si vas en un barco, el barco se mueve y las piezas
            // con fisica lo atraviesan y se pierden en el mar: entonces cae "a mano" y se queda apoyada en la cubierta
            // (se mueve con ella). Mantener R la trae igual.
            if (CargaLanzamiento() && !CercaDeMiBarco(punta)) { EmpezarFisica(punta, vel); return; }
            if (agua) punta.y = AlturaMar(punta);
            posVuelta = punta;
            velVueltaY = 0f;
            arrastrando = true;
            enAgua = agua;
            cayendo = !agua;
            velCaida = vel;
            apoyo = null;
            if (copia != null) copia.transform.SetParent(Mundo, true);
            if (agua) Tumbar();
            fase = Fase.Volviendo;
            Logger.LogDebug(arma.Clave.ToUpper() + ": " + (agua ? "flota en el agua" : "rebota y cae") + "; manten R para traerla");
            if (agua) { ShipItem it = AlgoCerca(punta, 0.7f, lanzadora); if (it != null) EngancharYa(it, punta); }
        }

        // Tu barco: lo que se ve casi no tiene piezas solidas. Las de verdad (palos, casco, cubierta) estan en una
        // copia invisible en otro sitio (walkCol), donde camina tu cuerpo. Aqui se lanza la bola en esa copia y el
        // golpe se trae de vuelta al barco que se ve. "pieza" es el barco que se ve (para que lo apoyado se mueva con el).
        private static readonly RaycastHit[] golpesBarco = new RaycastHit[16];
        private bool GolpeEnMiBarco(Vector3 desde, Vector3 dir, float largo, float radio, float maximo,
            out float dist, out Vector3 punto, out Vector3 normal, out Transform pieza, out string nombre)
        {
            dist = maximo; punto = Vector3.zero; normal = Vector3.up; pieza = null; nombre = null;
            Transform mundo = GameState.currentBoat;
            if (mundo == null || largo <= 0.0001f) return false;
            BoatRefs refs = mundo.GetComponentInParent<BoatRefs>();
            Transform copiaB = refs != null ? refs.walkCol : null;
            if (copiaB == null) return false;
            Vector3 a2 = copiaB.TransformPoint(mundo.InverseTransformPoint(desde));
            Vector3 d2 = copiaB.TransformDirection(mundo.InverseTransformDirection(dir));
            int n = Physics.SphereCastNonAlloc(a2, radio, d2, golpesBarco, largo, ~0, QueryTriggerInteraction.Ignore);
            bool hay = false;
            for (int i = 0; i < n; i++)
            {
                RaycastHit h = golpesBarco[i];
                if (h.collider == null || h.distance >= dist || (h.distance == 0f && h.point == Vector3.zero)) continue;
                if (!h.collider.transform.IsChildOf(copiaB) || EsJugador(h.collider)) continue;
                if (h.collider.GetComponentInParent<ItemRigidbody>() != null) continue;   // objetos sueltos en cubierta: no son el barco
                dist = h.distance; hay = true; nombre = h.collider.name;
                punto = mundo.TransformPoint(copiaB.InverseTransformPoint(h.point));
                normal = mundo.TransformDirection(copiaB.InverseTransformDirection(h.normal));
            }
            if (hay) pieza = mundo;
            return hay;
        }

        // Al quedarse quieta (en el agua o en el suelo) se tumba: el mango en horizontal, no clavada de punta
        private void Tumbar()
        {
            if (copia == null || arma == null) return;
            Vector3 m = copia.transform.rotation * arma.MangoDir;
            Vector3 plano = new Vector3(m.x, 0f, m.z);
            if (plano.sqrMagnitude < 0.0001f) plano = Vector3.forward;
            copia.transform.rotation = Quaternion.FromToRotation(m, plano.normalized) * copia.transform.rotation;
        }

        private static bool CercaDeMiBarco(Vector3 punto)
        {
            Transform barco = GameState.currentBoat;
            if (barco == null) return false;
            Rigidbody rb = barco.GetComponentInParent<Rigidbody>();
            Vector3 centro = rb != null ? rb.worldCenterOfMass : barco.position;
            return Vector3.Distance(punto, centro) < 40f;
        }

        // Si al caer queda junto a algo que se pueda traer (una caja flotando al lado), se engancha
        private ShipItem AlgoCerca(Vector3 punto, float radio, GarfioItem propio)
        {
            // solo los ganchos (arabe y asiatico) tienen forma para agarrar al tocar;
            // el hacha y el arpon solo enganchan si dan de lleno en vuelo
            if (!(propio is MikhtafItem) && !(propio is KaginawaItem)) return null;
            int n = Physics.OverlapSphereNonAlloc(punto, radio, cercanos, ~0, QueryTriggerInteraction.Ignore);
            ShipItem mejor = null; float mejorD = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                ShipItem it = ItemDe(cercanos[i]);
                if (it == null || it == propio || it == recienSoltado || Valido(it) != null) continue;
                float d = Vector3.Distance(cercanos[i].bounds.ClosestPoint(punto), punto);
                if (d < mejorD) { mejorD = d; mejor = it; }
            }
            return mejor;
        }

        // El gancho agarra con las puas, no con el mango: lo giramos para que las puas
        // queden metidas en el borde del objeto y el mango (con la cuerda) mire hacia ti
        private Vector3 OrientarGancho(ShipItem it, Vector3 punto, Vector3 mano)
        {
            Collider col = it.itemRigidbodyC != null ? it.itemRigidbodyC.GetComponentInChildren<Collider>() : null;
            Vector3 sitio = punto;
            if (col != null)
            {
                MeshCollider mc = col as MeshCollider;
                sitio = (mc != null && !mc.convex) ? col.bounds.ClosestPoint(punto) : col.ClosestPoint(punto);
            }
            Vector3 dir = sitio - mano;
            if (dir.sqrMagnitude < 0.0001f) return sitio;
            dir.Normalize();
            Transform t = copia.transform;
            Vector3 mangoAhora = t.TransformDirection(arma.MangoDir);
            t.rotation = Quaternion.FromToRotation(mangoAhora, dir) * t.rotation;
            Vector3 cabezaLocal = arma.ArgollaLocal + arma.MangoDir * Vector3.Dot(arma.FiloLocal - arma.ArgollaLocal, arma.MangoDir);
            t.position += (sitio + dir * 0.05f) - t.TransformPoint(cabezaLocal);   // las puas un pelin por dentro del borde
            return sitio;
        }

        private void EngancharYa(ShipItem it, Vector3 punto)
        {
            Camera cam = Camera.main;
            objetivo = it;
            cuerpo = it.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
            if (copia != null && cam != null) punto = OrientarGancho(it, punto, Mano(cam.transform));
            golpeLocal = it.transform.InverseTransformPoint(punto);
            if (copia != null) copia.transform.SetParent(objetivo.transform, true);
            largo = cam != null ? Vector3.Distance(Mano(cam.transform), objetivo.transform.position) : 5f;
            inicio = Time.time;
            cayendo = false; apoyo = null;
            fase = Fase.Clavada;
            Logger.LogDebug(arma.Clave.ToUpper() + ": enganchada al caer junto a '" + it.name + "'");
        }

        // Un paso de la caida libre (con rebotes). Se para en algo plano, o flota al llegar al agua.
        private void Caer(float dt)
        {
            velCaida += Vector3.down * 9.81f * dt;
            Vector3 paso = velCaida * dt;
            float l = paso.magnitude;
            if (l > 0.0001f)
            {
                int n = Physics.SphereCastNonAlloc(posVuelta, 0.06f, paso / l, golpesVuelo, l, ~0, QueryTriggerInteraction.Ignore);
                float mejor = float.MaxValue; int cual = -1;
                for (int i = 0; i < n; i++)
                {
                    RaycastHit h = golpesVuelo[i];
                    if (h.collider == null || h.distance >= mejor || (h.distance == 0f && h.point == Vector3.zero) || EsJugador(h.collider)) continue;
                    if (lanzadora != null && (h.collider.transform.IsChildOf(lanzadora.transform) || (lanzadora.itemRigidbodyC != null && h.collider.transform.IsChildOf(lanzadora.itemRigidbodyC.transform)))) continue;
                    mejor = h.distance; cual = i;
                }
                bool hay = cual >= 0; Vector3 hp = Vector3.zero, hn = Vector3.up; Transform ht = null;
                if (hay) { hp = golpesVuelo[cual].point; hn = golpesVuelo[cual].normal; ht = golpesVuelo[cual].collider.transform; }
                float dB; Vector3 pB, nB; Transform tB; string nomB;
                if (GolpeEnMiBarco(posVuelta, paso / l, l, 0.06f, mejor, out dB, out pB, out nB, out tB, out nomB)) { hay = true; hp = pB; hn = nB; ht = tB; }
                if (hay)
                {
                    posVuelta = hp + hn * 0.03f;
                    if (hn.y > 0.55f || velCaida.sqrMagnitude < 0.5f)
                    {
                        // se queda apoyada; si es algo que se mueve, se va con ello
                        cayendo = false;
                        apoyo = ht;
                        apoyoLocal = apoyo.InverseTransformPoint(posVuelta);
                        Tumbar();
                        ShipItem it = AlgoCerca(posVuelta, 0.7f, lanzadora); if (it != null) EngancharYa(it, posVuelta);
                    }
                    else velCaida = Vector3.Reflect(velCaida, hn) * 0.35f;   // rebota en la pared
                    return;
                }
            }
            posVuelta += paso;
            float marCaida = AlturaMar(posVuelta);
            if (posVuelta.y <= marCaida) { posVuelta.y = marCaida; cayendo = false; enAgua = true; apoyo = null; Tumbar(); ShipItem it = AlgoCerca(posVuelta, 0.7f, lanzadora); if (it != null) EngancharYa(it, posVuelta); }
        }

        // Modo con carga, R pulsado con el arma lanzada: si lleva algo enganchado, lo suelta (el arma se queda ahi)
        public void PulsarCargado()
        {
            if (fase != Fase.Clavada || copia == null || arma == null) return;
            Logger.LogDebug(arma.Clave.ToUpper() + ": sueltas '" + (objetivo != null ? objetivo.name : "-") + "' (sigues con la cuerda)");
            recienSoltado = objetivo;   // al recoger la cuerda no se vuelve a enganchar en lo mismo
            Vector3 punta = copia.transform.TransformPoint(arma.FiloLocal);
            objetivo = null; cuerpo = null;
            Posar(punta, false, Vector3.zero);
        }

        private void Volver(Transform c, Vector3 punta)
        {
            desde = punta;
            tVuelo = 0f;
            durVuelo = Mathf.Max(0.3f, Vector3.Distance(desde, Mano(c)) / arma.Vel * 1.5f);
            fase = Fase.Volviendo;
        }

        // El arpón clavado se pone en la línea de la cuerda (el palo hacia ti). Cuando el objeto se acerca,
        // se va poniendo de pie (punta clavada hacia abajo, palo hacia arriba) para no atravesarte
        private void ColocarArponClavado(Transform c)
        {
            Vector3 golpe = objetivo.transform.TransformPoint(golpeLocal);
            Vector3 hacia = golpe - Mano(c);
            float largoArpon = (arma.FiloLocal - arma.ArgollaLocal).magnitude;
            float cerca = Mathf.Clamp01((largoArpon + 1f - hacia.magnitude) / largoArpon);   // 0 = lejos, 1 = pegado a ti
            Vector3 dir = Vector3.Slerp(hacia.normalized, Vector3.down, cerca);
            Quaternion rot = GiroClavada(arma, dir);
            copia.transform.rotation = rot;
            copia.transform.position = golpe - rot * arma.FiloLocal + dir * arma.Hundir;
        }

        // Crea el pez que toca en esta zona del mar (el mismo que saldría con la caña) clavado en la punta
        private bool SacarPez(Vector3 donde)
        {
            try
            {
                object oceano = AccessTools.Field(typeof(OceanFishes), "instance").GetValue(null);
                if (oceano == null) { Logger.LogWarning("ARPON: no encuentro los peces del mar"); return false; }
                GameObject modelo = AccessTools.Method(typeof(OceanFishes), "GetFish").Invoke(oceano, new object[] { copia.transform }) as GameObject;
                if (modelo == null) { Logger.LogDebug("ARPON: aqui no hay peces"); return false; }
                GameObject pez = Instantiate(modelo, donde, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f));
                ShipItem si = pez.GetComponent<ShipItem>();
                if (si == null) { Destroy(pez); Logger.LogWarning("ARPON: el pez '" + modelo.name + "' no es un objeto"); return false; }
                Traverse.Create(si).Field("sold").SetValue(true);
                SaveablePrefab guardable = pez.GetComponent<SaveablePrefab>();
                MethodInfo registrar = guardable != null ? AccessTools.Method(typeof(SaveablePrefab), "RegisterToSave") : null;
                if (registrar != null && registrar.GetParameters().Length == 0) { guardable.Start(); registrar.Invoke(guardable, null); }   // Start antes de apuntarlo: si el juego guarda en este mismo instante, el objeto ya esta preparado (aviso de JohnGilb)
                else Logger.LogWarning("ARPON: no he podido apuntar el pez para guardarlo en la partida");
                Logger.LogDebug("ARPON: pez pescado: '" + modelo.name + "'");
                StartCoroutine(EngancharPez(si));
                return true;
            }
            catch (System.Exception e) { Logger.LogWarning("ARPON: no he podido pescar: " + (e.InnerException ?? e).Message); return false; }
        }

        // El pez necesita un momento para tener su física; después se tira de él como de cualquier objeto
        private IEnumerator EngancharPez(ShipItem pez)
        {
            // Primero esperamos un momento siempre (el arpón aún no ha pasado a "pescando" cuando esto empieza)
            yield return new WaitForFixedUpdate();
            for (int i = 0; i < 150 && pez != null && pez.itemRigidbodyC == null; i++) yield return new WaitForFixedUpdate();
            if (fase != Fase.Pescando || copia == null) yield break;
            Camera cam = Camera.main;
            if (pez == null || pez.itemRigidbodyC == null || cam == null) { Soltar("el pez se ha escapado"); yield break; }
            objetivo = pez;
            cuerpo = pez.itemRigidbodyC.GetComponent<Rigidbody>(); Despertar(cuerpo);
            golpeLocal = pez.transform.InverseTransformPoint(copia.transform.TransformPoint(arma.FiloLocal));
            copia.transform.SetParent(pez.transform, true);
            largo = Vector3.Distance(Mano(cam.transform), pez.transform.position);
            inicio = Time.time;
            fase = Fase.Clavada;
            Logger.LogDebug("ARPON: pez clavado, tira de la cuerda");
        }

        // ---------------- Fisica de verdad tras el primer golpe (modo con carga) ----------------
        // El arma pasa a ser un objeto fisico: rebota, da tumbos, cae al suelo y flota en el agua.
        // La cuerda la sujeta desde la argolla: no pasa de su largo, y si mantienes el boton la recoges y se arrastra.
        private Rigidbody fisica;
        private float cuerdaLargo;
        private static Collider cuerpoJugador;

        private void EmpezarFisica(Vector3 punta, Vector3 vel)
        {
            if (copia == null) return;
            copia.transform.SetParent(Mundo, true);
            // una caja de choque del tamano del arma
            Bounds b = new Bounds(); bool hay = false;
            foreach (MeshFilter mf in copia.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                Vector3 c0 = copia.transform.InverseTransformPoint(mf.transform.TransformPoint(mb.min));
                Vector3 c1 = copia.transform.InverseTransformPoint(mf.transform.TransformPoint(mb.max));
                if (!hay) { b = new Bounds(c0, Vector3.zero); hay = true; } else b.Encapsulate(c0);
                b.Encapsulate(c1);
            }
            BoxCollider caja = copia.AddComponent<BoxCollider>();
            if (hay) { caja.center = b.center; caja.size = Vector3.Max(b.size, Vector3.one * 0.05f); }
            fisica = copia.AddComponent<Rigidbody>();
            fisica.mass = Mathf.Max(0.5f, arma.Masa);
            fisica.drag = 0.15f;
            fisica.angularDrag = 0.6f;
            fisica.interpolation = RigidbodyInterpolation.Interpolate;
            fisica.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            fisica.velocity = vel;
            fisica.angularVelocity = Random.insideUnitSphere * 6f;
            if (cuerpoJugador == null) { CharacterController cc = FindObjectOfType<CharacterController>(); if (cc != null) cuerpoJugador = cc; }
            if (cuerpoJugador != null) Physics.IgnoreCollision(cuerpoJugador, caja);
            // Que no choque con tu barco: al recogerla a toda vela golpeaba el casco y el juego lo contaba como un golpe que dana
            Transform barco = GameState.currentBoat != null ? GameState.currentBoat : GameState.lastBoat;
            if (barco != null)
            {
                Rigidbody brb = barco.GetComponentInParent<Rigidbody>();
                Transform raizB = brb != null ? brb.transform : barco;
                foreach (Collider col in raizB.GetComponentsInChildren<Collider>(true))
                    if (col != null && col != caja) Physics.IgnoreCollision(caja, col, true);
            }
            Camera cam = Camera.main;
            cuerdaLargo = cam != null ? Mathf.Min(Alcance, Vector3.Distance(Mano(cam.transform), copia.transform.TransformPoint(arma.ArgollaLocal)) + 0.3f) : Alcance;
            cayendo = false; apoyo = null; arrastrando = true;
            fase = Fase.Volviendo;
            Logger.LogDebug(arma.Clave.ToUpper() + ": pasa a fisica (rebota y cae); manten el boton para recoger la cuerda");
        }

        private void QuitarFisica()
        {
            if (fisica != null) Destroy(fisica);
            if (copia != null) { BoxCollider bc = copia.GetComponent<BoxCollider>(); if (bc != null) Destroy(bc); }
            fisica = null;
        }

        private void PasoFisica()
        {
            Camera cam = Camera.main;
            if (cam == null || copia == null || fisica == null) return;
            float dt = Time.fixedDeltaTime;
            Vector3 punta = copia.transform.TransformPoint(arma.FiloLocal);
            // flota: empuje hacia arriba cuando esta bajo el agua, y el agua frena
            float mar = AlturaMar(fisica.position);
            float hondo = mar - fisica.position.y;
            if (hondo > -0.05f)
            {
                float k = Mathf.Clamp01((hondo + 0.05f) / 0.25f);
                fisica.AddForce(Vector3.up * 9.81f * 1.7f * k, ForceMode.Acceleration);
                fisica.velocity *= 1f - Mathf.Clamp01(2.5f * dt * k);
                fisica.angularVelocity *= 1f - Mathf.Clamp01(3f * dt * k);
            }
            // la cuerda
            Vector3 mano = Mano(cam.transform), argolla = copia.transform.TransformPoint(arma.ArgollaLocal);
            Vector3 hacia = mano - argolla; float dist = hacia.magnitude;
            if (TirandoCuerda) cuerdaLargo = Mathf.Max(0.6f, cuerdaLargo - 7f * dt);   // recoges cuerda
            else cuerdaLargo = Mathf.Clamp(Mathf.Max(cuerdaLargo, dist), 0.6f, Alcance);   // floja: se queda como esta
            if (dist > cuerdaLargo && dist > 0.001f)
            {
                Vector3 dir = hacia / dist;
                float tiro = (dist - cuerdaLargo) * 60f - Vector3.Dot(fisica.GetPointVelocity(argolla), dir) * 6f;
                if (tiro > 0f) fisica.AddForceAtPosition(dir * tiro * fisica.mass, argolla, ForceMode.Force);
            }
            // al arrastrarla, engancha lo que se pueda traer junto a la punta
            if (fisica.velocity.sqrMagnitude > 0.04f)
            {
                ShipItem it = AlgoCerca(punta, 0.45f, lanzadora);
                if (it != null) { QuitarFisica(); EngancharYa(it, punta); return; }
            }
            if (TirandoCuerda && dist < 1.3f) { QuitarFisica(); Soltar("ha vuelto"); }
        }

        private void FixedUpdate()
        {
            if (fase == Fase.Volviendo && fisica != null) { PasoFisica(); return; }
            if (fase != Fase.Clavada) return;
            Camera cam = Camera.main;
            if (cam == null || cuerpo == null || objetivo == null) { Soltar("se ha perdido el objeto"); return; }
            if (objetivo.held != null) { Soltar("lo has cogido"); return; }

            // Cuando el objeto entra en un barco, el juego mueve su física a una "copia" del barco
            // en otro sitio: esta conversión lleva tu mano a ese mismo sitio para tirar siempre bien
            Matrix4x4 aFisica = cuerpo.transform.localToWorldMatrix * objetivo.transform.worldToLocalMatrix;
            Vector3 mano = aFisica.MultiplyPoint3x4(Mano(cam.transform));
            Vector3 hacia = mano - cuerpo.position;
            float dist = hacia.magnitude;

            largo = Mathf.Min(largo, dist + 0.5f);
            largo = Mathf.Max(CuerdaMin, largo - Recoger * Time.fixedDeltaTime);

            if (dist <= CuerdaMin + 0.6f) inicio = Time.time;
            else if (Time.time - inicio > TiempoMax) { Soltar("ha tardado demasiado"); return; }

            float estirada = dist - largo;
            if (estirada <= 0f) return;
            Despertar(cuerpo);   // si se habia vuelto a dormir en el suelo, la cuerda lo despierta
            Vector3 dir = hacia / dist;
            float tiro = Mathf.Min(estirada * Rigidez, TiroMax) - Vector3.Dot(cuerpo.velocity, dir) * Freno;
            if (tiro > 0f) cuerpo.AddForce(dir * tiro, ForceMode.Acceleration);
            if (estirada > 0.8f)
                cuerpo.AddForce(aFisica.MultiplyVector(Vector3.up).normalized * Mathf.Min((estirada - 0.8f) * 12f, 14f), ForceMode.Acceleration);
            cuerpo.WakeUp();
        }

        private void DibujarCuerda(Transform c)
        {
            if (cuerda == null)
            {
                GameObject go = new GameObject("HachaCuerda");
                DontDestroyOnLoad(go);
                cuerda = go.AddComponent<LineRenderer>();
                cuerda.positionCount = 2;
                cuerda.startWidth = 0.015f;
                cuerda.endWidth = 0.015f;
                cuerda.material = new Material(Shader.Find("Sprites/Default"));
                Color color = new Color(0.72f, 0.63f, 0.48f);   // como la cuerda del modelo
                cuerda.startColor = color;
                cuerda.endColor = color;
            }
            cuerda.enabled = true;
            cuerda.SetPosition(0, Mano(c));
            Vector3 fin = copia != null ? copia.transform.TransformPoint(arma.ArgollaLocal)
                : (objetivo != null ? objetivo.transform.TransformPoint(golpeLocal) : Mano(c));
            cuerda.SetPosition(1, fin);
        }

        // Guarda el hacha en el inventario (o, si está lleno, la deja a tus pies) y te pone en la mano lo que traías
        private IEnumerator GuardarYCoger(GarfioItem h, ShipItem traido)
        {
            yield return new WaitForFixedUpdate();
            if (h == null || h.held != null) yield break;
            if (!AlInventario(h)) PonerAPies(h);
            yield return new WaitForFixedUpdate();
            Camera cam = Camera.main;
            if (traido != null && traido.held == null && cam != null &&
                Vector3.Distance(Ojos(cam.transform), traido.transform.position) < 3.5f)
            {
                AlasManos(traido);
            }
        }

        // Mete el hacha en un hueco libre del inventario, con la misma orden del juego que cuando guardas algo a mano
        // (GPButtonInventorySlot.InsertItem), en el momento y sin esperas: asi no puede quedar apuntada en un hueco
        // si mientras tanto la coges tu u otro mod la guarda en otro hueco.
        private bool AlInventario(GarfioItem h)
        {
            if (h == null || h.held != null || h.itemRigidbodyC == null) return false;
            if (h.itemRigidbodyC.GetCurrentInventorySlot() != null) return true;   // ya esta guardada
            GPButtonInventorySlot[] huecos = GPButtonInventorySlot.inventorySlots;
            if (huecos == null) return false;
            foreach (GPButtonInventorySlot hueco in huecos) if (hueco != null && hueco.currentItem == h) return true;
            foreach (GPButtonInventorySlot hueco in huecos)
            {
                if (hueco == null || hueco.currentItem != null) continue;
                try
                {
                    hueco.InsertItem(h);
                    Logger.LogDebug("Hook: stored in inventory slot " + hueco.slotIndex);
                    return true;
                }
                catch (System.Exception e) { Logger.LogWarning("Hook: could not store it in the inventory: " + e.Message); return false; }
            }
            Logger.LogDebug("Hook: no free inventory slot");
            return false;
        }

        // Seguridad: si un hueco del inventario dice tener uno de nuestros objetos pero el objeto ya no esta en el
        // (lo llevas en la mano o esta en el suelo), el hueco se queda "fantasma": lo vaciamos.
        private float proximaRevision;
        private void RevisarHuecos()
        {
            if (Time.time < proximaRevision) return;
            proximaRevision = Time.time + 1f;
            GPButtonInventorySlot[] huecos = GPButtonInventorySlot.inventorySlots;
            if (huecos == null) return;
            foreach (GPButtonInventorySlot hueco in huecos)
            {
                if (hueco == null) continue;
                GarfioItem g = hueco.currentItem as GarfioItem;
                if (g == null) continue;
                bool dentro = g.held == null && g.itemRigidbodyC != null && g.itemRigidbodyC.GetCurrentInventorySlot() == hueco.transform;
                if (!dentro)
                {
                    hueco.currentItem = null;
                    Logger.LogWarning("Hook: inventory slot " + hueco.slotIndex + " still pointed to the " + g.name + " (which is not in it): slot freed");
                }
            }
        }

        // El hacha aparece en el suelo, a tus pies (así no cae por la borda)
        private void PonerAPies(GarfioItem h)
        {
            Camera cam = Camera.main;
            if (h == null || h.held != null || h.itemRigidbodyC == null || cam == null) return;
            Rigidbody rb = h.itemRigidbodyC.GetComponent<Rigidbody>();
            if (rb == null) return;
            Vector3 pies = Ojos(cam.transform) - Vector3.up * 1.3f;
            // Por si el hacha ya está dentro del barco (su física va aparte), llevamos el punto a ese sitio
            Matrix4x4 aFisica = rb.transform.localToWorldMatrix * h.transform.worldToLocalMatrix;
            Vector3 destino = aFisica.MultiplyPoint3x4(pies);
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = destino;
            rb.transform.position = destino;
            Logger.LogDebug("HACHA: puesta a tus pies");
        }

        // Te pone en la mano un objeto, con la misma orden del juego que cuando coges algo con F
        private void AlasManos(ShipItem item)
        {
            GoPointer puntero = FindObjectOfType<GoPointer>();
            if (puntero == null) return;
            foreach (MethodInfo m in typeof(GoPointer).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (m.Name != "PickUpItem") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != 1 || !ps[0].ParameterType.IsAssignableFrom(item.GetType())) continue;
                try { m.Invoke(puntero, new object[] { item }); Logger.LogDebug("HACHA: te doy '" + item.name + "'"); return; }
                catch (System.Exception e) { Logger.LogWarning("HACHA: no he podido darte el objeto: " + (e.InnerException ?? e).Message); }
            }
        }

        public void Soltar(string motivo)
        {
            if (fase == Fase.Nada) return;
            Logger.LogDebug("HACHA: " + motivo);
            fase = Fase.Nada;
            objetivo = null;
            cuerpo = null;
            fisica = null;
            if (copia != null) Destroy(copia);
            copia = null;
            if (lanzadora != null) lanzadora.Esconder(false);
            lanzadora = null;
            arma = null;
            if (cuerda != null) cuerda.enabled = false;
        }
    }
}
