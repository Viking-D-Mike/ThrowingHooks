using UnityEngine;

namespace GarfioMod
{
    // Lo que llevas en la mano (el hacha o el arpón). Con la tecla de usar (R) lo lanzas;
    // R otra vez suelta la cuerda y vuelve a tu mano.
    [DefaultExecutionOrder(1000)]
    public abstract class GarfioItem : ShipItem
    {
        // Los ajustes de cada objeto (hacha o arpón)
        public abstract Arma Datos { get; }

        private bool pulsadoEsteFotograma, pulsadoAntes;
        private float ultimoPulso = -10f;   // cuando llego la ultima vez el aviso de "R pulsada"
        private bool botonLiberado = true;
        private bool cargando;
        private float carga;
        private Renderer[] dibujos;
        private Component colgable;   // componente de HooksHangMore, si está instalado

        public bool Cargando { get { return cargando; } }
        public void CancelarCarga()
        {
            cargando = false; carga = 0f; Plugin.CargaMira = -1f;
            botonLiberado = false;   // hasta que sueltes el boton no empieza otra carga
        }

        public override void OnBuy()
        {
            // Al comprarlo la tecla de usar sigue pulsada: esperamos a que se suelte
            botonLiberado = false;
        }

        public override void OnAltHeld()
        {
            pulsadoEsteFotograma = true;
            ultimoPulso = Time.unscaledTime;
        }

        public override void ExtraLateUpdate()
        {
            Arma a = Datos;
            // El aviso de "R pulsada" y esta cuenta no siempre van en el mismo orden (en el barco a veces se cruzan):
            // un fotograma sin aviso no es soltar la tecla. Se da por soltada si pasa una decima sin avisos.
            bool pulsa = pulsadoEsteFotograma || Time.unscaledTime - ultimoPulso < 0.1f;
            pulsadoEsteFotograma = false;
            bool recien = pulsa && !pulsadoAntes;
            if (held != null && sold) { Plugin.EnMano = this; Plugin.VistoEnMano = Time.time; }   // para el punto de mira
            pulsadoAntes = pulsa;
            if (!pulsa) botonLiberado = true;
            if (a == null) return;

            // Si HooksHangMore está instalado, la posición en el gancho se actualiza con los ajustes (F1)
            if (Plugin.TipoAttachable != null && Plugin.PropPosColgado != null && Plugin.PropGiroColgado != null)
            {
                if (colgable == null) colgable = GetComponent(Plugin.TipoAttachable);
                if (colgable != null)
                {
                    Plugin.PropPosColgado.SetValue(colgable, new Vector3(a.ColgX.Value, a.ColgY.Value, a.ColgZ.Value), null);
                    Plugin.PropGiroColgado.SetValue(colgable, new Vector3(a.ColgRotX.Value, a.ColgRotY.Value, a.ColgRotZ.Value), null);
                }
            }

            holdDistance = a.ManoDistancia.Value + (Plugin.ManoZ != null ? Plugin.ManoZ.Value : 0f) - (cargando ? 0.25f * carga : 0f);   // al cargar, el brazo va atras
            holdHeight = a.ManoAltura.Value + (Plugin.ManoY != null ? Plugin.ManoY.Value : 0f);
            if (held == null) { if (cargando) CancelarCarga(); return; }   // si deja de estar en tu mano, no queda una carga pendiente

            Vector3 g = new Vector3(a.GiroX.Value, a.GiroY.Value, a.GiroZ.Value);
            if (g.sqrMagnitude > 0.0001f) transform.Rotate(g, Space.Self);

            // Desplazamiento lateral (por ejemplo, el arpón sobre el hombro)
            Camera cam = Camera.main;
            float lado = a.ManoLado.Value + (Plugin.ManoX != null ? Plugin.ManoX.Value : 0f);
            if (cam != null && Mathf.Abs(lado) > 0.001f) transform.position += cam.transform.right * lado;

            if (Plugin.Instancia == null) return;
            // Modo Realistic: mantener R carga el lanzamiento (hasta 1 s); al soltar, sale con esa fuerza
            if (cargando)
            {
                if (pulsa) { carga = Mathf.Min(1f, carga + Time.deltaTime); Plugin.CargaMira = carga; }
                else
                {
                    cargando = false; Plugin.CargaMira = -1f;
                    // Un toque sin cargar no lanza (evita lanzamientos sin querer)
                    if (carga < 0.12f) { Plugin.Log.LogDebug("CARGA: toque corto (" + carga.ToString("F2") + "), no se lanza"); return; }
                    Plugin.Log.LogDebug("CARGA: lanzada con " + carga.ToString("F2"));
                    Plugin.Instancia.LanzarConFuerza(this, carga);
                }
                return;
            }
            if (Plugin.CargaLanzamiento())
            {
                // Con carga: R sin lanzar = cargar; con el arma lanzada, mantener R = arrastrar la cuerda
                Plugin.TirandoCuerda = pulsa && Plugin.Instancia.Volando();
                if (recien && sold && botonLiberado)
                {
                    if (!Plugin.Instancia.Volando()) { cargando = true; carga = 0f; Plugin.CargaMira = 0f; }
                    // con el arma ya lanzada, R solo sirve para tirar de la cuerda (mantenerlo)
                }
                return;
            }
            if (recien && sold && botonLiberado) Plugin.Instancia.PulsarUsar(this);
        }

        // Mientras vuela, el de tu mano no se ve. No apagamos el dibujo (el juego suelta lo
        // que llevas en la mano si deja de "verse"): le ponemos un material totalmente transparente
        private Material[][] originales;
        private static Material invisible;

        public void Esconder(bool si)
        {
            if (dibujos == null) dibujos = GetComponentsInChildren<Renderer>();
            if (invisible == null)
            {
                invisible = new Material(Shader.Find("Sprites/Default"));
                invisible.color = new Color(0f, 0f, 0f, 0f);
            }
            if (si)
            {
                if (originales != null) return;   // ya está escondido
                originales = new Material[dibujos.Length][];
                for (int i = 0; i < dibujos.Length; i++)
                {
                    if (dibujos[i] == null) continue;
                    originales[i] = dibujos[i].sharedMaterials;
                    Material[] nuevos = new Material[originales[i].Length];
                    for (int k = 0; k < nuevos.Length; k++) nuevos[k] = invisible;
                    dibujos[i].sharedMaterials = nuevos;
                }
            }
            else
            {
                if (originales == null) return;
                for (int i = 0; i < dibujos.Length; i++)
                    if (dibujos[i] != null && originales[i] != null) dibujos[i].sharedMaterials = originales[i];
                originales = null;
            }
        }
    }

    public class HachaItem : GarfioItem
    {
        public override Arma Datos { get { return Plugin.Hacha; } }
    }

    public class ArponItem : GarfioItem
    {
        public override Arma Datos { get { return Plugin.Arpon; } }
    }

    public class MikhtafItem : GarfioItem
    {
        public override Arma Datos { get { return Plugin.Mikhtaf; } }
    }

    public class KaginawaItem : GarfioItem
    {
        public override Arma Datos { get { return Plugin.Kaginawa; } }
    }
}
