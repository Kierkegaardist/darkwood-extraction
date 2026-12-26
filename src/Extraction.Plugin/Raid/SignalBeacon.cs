using System;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// Small beacon light. Darkwood draws its world through its own Light2D meshes, so a Unity Light alone
    /// is barely visible; the native "Light" prefab does the visible work and the Unity Light covers lit materials.
    /// </summary>
    internal sealed class SignalBeacon : MonoBehaviour
    {
        private const float UpdateInterval = 0.1f;
        private const float SignalPulseHz = 3.5f;
        private const float SignalHighlight = 0.55f;

        private Light _light;
        private Light2D _light2D;
        private Color _color;
        private float _intensity;
        private float _pulseSpeed;
        private float _pulseDepth;
        private float _phase;
        private float _nextUpdate;
        private bool _signalling;
        private float _signalStart;

        public static SignalBeacon Attach(GameObject host, Color color, float range, float intensity, float pulseSpeed, float pulseDepth)
        {
            GameObject holder = new GameObject("ExtractionBeacon");
            holder.transform.SetParent(host.transform, true);
            holder.transform.position = host.transform.position + new Vector3(0f, 60f, 0f);

            SignalBeacon beacon = holder.AddComponent<SignalBeacon>();
            beacon._color = color;
            beacon._intensity = intensity;
            beacon._pulseSpeed = pulseSpeed;
            beacon._pulseDepth = Mathf.Clamp01(pulseDepth);
            beacon._phase = Mathf.Abs(host.transform.position.x * 0.013f + host.transform.position.z * 0.007f);

            Light light = holder.AddComponent<Light>();
            light.type = LightType.Point;
            light.shadows = LightShadows.None;
            light.color = color;
            light.range = range;
            light.intensity = intensity;
            beacon._light = light;

            try
            {
                UnityEngine.Object prefab = Resources.Load("Prefabs/Light");
                if (prefab is GameObject)
                {
                    GameObject native = global::Core.AddPrefab(prefab, host.transform.position, Quaternion.Euler(90f, 0f, 0f), holder, true);
                    beacon._light2D = native.GetComponent<Light2D>();
                    if (beacon._light2D != null)
                    {
                        beacon._light2D.lightsPlayer = false;
                        beacon._light2D.updateGraph = false;
                        beacon._light2D.LightRadius = range;
                        beacon._light2D.LightColor = color;
                    }
                }
            }
            catch (Exception)
            {
                beacon._light2D = null;
            }

            return beacon;
        }

        /// <summary>
        /// While active, the beacon pulses quickly between its own colour and a brighter tint instead of idling.
        /// Touches Light2D.LightColor only, so the light never rebuilds its mesh.
        /// </summary>
        public void SetSignalling(bool active)
        {
            if (_signalling == active)
                return;
            _signalling = active;
            _signalStart = Time.time;
            _nextUpdate = 0f;
            if (!active && _light2D != null)
                _light2D.LightColor = _color;
        }

        private void Update()
        {
            if (_signalling)
            {
                // Every frame: the idle interval is too coarse for a pulse this fast.
                if (_light2D != null)
                {
                    float pulse = 0.5f - 0.5f * Mathf.Cos((Time.time - _signalStart) * SignalPulseHz * 2f * Mathf.PI);
                    Color highlight = Color.Lerp(_color, Color.white, SignalHighlight);
                    highlight.a = _color.a;
                    _light2D.LightColor = Color.Lerp(_color, highlight, pulse);
                }

                return;
            }

            if (Time.time < _nextUpdate)
                return;
            _nextUpdate = Time.time + UpdateInterval;

            float wave = 0.5f + 0.5f * Mathf.Sin(Time.time * _pulseSpeed + _phase);
            float flicker = Mathf.PerlinNoise(Time.time * 3f, _phase) * 0.15f;
            float level = Mathf.Clamp01(1f - _pulseDepth * wave - flicker);

            if (_light != null)
                _light.intensity = _intensity * level;

            // Colour only: changing Light2D.LightIntensity would rebuild its whole ray mesh.
            if (_light2D != null)
                _light2D.LightColor = new Color(_color.r * level, _color.g * level, _color.b * level, _color.a);
        }
    }
}
