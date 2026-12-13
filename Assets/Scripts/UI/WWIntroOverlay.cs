using System.Collections;
using UnityEngine;

/// <summary>
/// Pantalla de introducción totalmente independiente del HUD, la IA y el sistema de turnos.
/// Se reproduce una vez por ejecución de la aplicación, incluso si se recarga la escena.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(CanvasGroup))]
public sealed class WWIntroOverlay : MonoBehaviour
{
    [Header("Duración de la intro")]
    [SerializeField, Min(0f)] private float segundosVisible = 4f;
    [SerializeField, Min(0f)] private float segundosDesvanecer = 1.25f;

    private static bool seHaMostradoEnEstaEjecucion;
    private CanvasGroup grupo;

    // Reinicia la marca al arrancar una nueva ejecución,
    // también si Unity tiene desactivado Domain Reload en las opciones de Play Mode.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void RestablecerAlIniciarJuego()
    {
        seHaMostradoEnEstaEjecucion = false;
    }

    private void Awake()
    {
        grupo = GetComponent<CanvasGroup>();

        // El botón "Jugar de nuevo" recarga la escena, pero no reinicia esta variable estática.
        if (seHaMostradoEnEstaEjecucion)
        {
            OcultarIntro();
            return;
        }

        seHaMostradoEnEstaEjecucion = true;
        grupo.alpha = 1f;
        grupo.interactable = false;
        grupo.blocksRaycasts = true;
    }

    private void Start()
    {
        StartCoroutine(ReproducirIntro());
    }

    private IEnumerator ReproducirIntro()
    {
        if (segundosVisible > 0f)
            yield return new WaitForSecondsRealtime(segundosVisible);

        float tiempo = 0f;
        while (tiempo < segundosDesvanecer)
        {
            tiempo += Time.unscaledDeltaTime;
            float progreso = Mathf.Clamp01(tiempo / segundosDesvanecer);
            grupo.alpha = 1f - Mathf.SmoothStep(0f, 1f, progreso);
            yield return null;
        }

        OcultarIntro();
    }

    private void OcultarIntro()
    {
        grupo.alpha = 0f;
        grupo.blocksRaycasts = false;
        grupo.interactable = false;
        gameObject.SetActive(false);
    }
}
