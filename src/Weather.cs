// Ambient weather for the header: temperature and humidity where the laptop is.
//  Location: Windows' own location service if allowed (precise), otherwise the approximate location of the
//            internet connection (IP geolocation, ipwho.is). Coordinates are rounded to ~1 km before being sent.
//  Weather:  Open-Meteo (open source, free, no API key): the model grid point closest to that location.
//  Place name for device coordinates: BigDataCloud's free reverse-geocoding endpoint.
// Location refreshes hourly, weather every 15 minutes, all on a background timer.
using System;
using System.Collections.Generic;
using System.Device.Location;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LaptopWidget
{
    public class WeatherInfo
    {
        public double TempC, FeelsLikeC, Humidity;
        public int Code;
        public bool IsDay;
        public string Place;        // city or town name
        public string Region;       // state / province and country code
        public string LocationSource;   // "device location" or "IP location (approximate)"
        public DateTime Updated;
        public string Error;
    }

    public sealed class WeatherService : IDisposable
    {
        static readonly TimeSpan WeatherEvery = TimeSpan.FromMinutes(15), LocationEvery = TimeSpan.FromHours(1);
        readonly Timer _timer;
        readonly object _lock = new object();
        WeatherInfo _latest;
        double? _lat, _lon;
        string _place, _region, _locSource;
        DateTime _locAt = DateTime.MinValue, _weatherAt = DateTime.MinValue;
        int _busy;

        public WeatherService()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            _timer = new Timer(_ => Tick(), null, 1000, 60 * 1000);   // check every minute; fetch only when due
        }

        public WeatherInfo Latest { get { lock (_lock) return _latest; } }

        /// off: no location or weather requests at all (the widget then makes no network connections)
        volatile bool _enabled = true;
        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                _enabled = value;
                if (!value) { lock (_lock) _latest = null; _lat = null; _lon = null; _locAt = DateTime.MinValue; _weatherAt = DateTime.MinValue; }
                else ThreadPool.QueueUserWorkItem(_ => Tick());
            }
        }

        /// force a refresh (e.g. after the laptop moves or wakes up)
        public void RefreshNow() { if (!_enabled) return; _locAt = DateTime.MinValue; _weatherAt = DateTime.MinValue; ThreadPool.QueueUserWorkItem(_ => Tick()); }

        void Tick()
        {
            if (!_enabled) return;
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                DateTime now = DateTime.Now;
                if (now - _locAt >= LocationEvery || !_lat.HasValue) { if (Locate()) _locAt = now; }
                if (_lat.HasValue && now - _weatherAt >= WeatherEvery) { if (FetchWeather()) _weatherAt = now; }
            }
            catch (Exception ex) { SetError(ex.Message); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        static string Get(string url)
        {
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "LaptopWidget/1.0";
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }
        static Dictionary<string, object> Json(string s) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(s); }
        static double D(object o) { return Convert.ToDouble(o, CultureInfo.InvariantCulture); }
        static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
        static string Coord(double v) { return Math.Round(v, 2).ToString("0.00", CultureInfo.InvariantCulture); }   // ~1 km

        bool Locate()
        {
            // 1. Windows location service (only if the user allows desktop apps to use location)
            try
            {
                using (var w = new GeoCoordinateWatcher(GeoPositionAccuracy.Default))
                {
                    if (w.TryStart(false, TimeSpan.FromSeconds(6)) && !w.Position.Location.IsUnknown)
                    {
                        double lat = w.Position.Location.Latitude, lon = w.Position.Location.Longitude;
                        string place = null, region = null;
                        try
                        {
                            var r = Json(Get("https://api.bigdatacloud.net/data/reverse-geocode-client?latitude=" + Coord(lat) + "&longitude=" + Coord(lon) + "&localityLanguage=en"));
                            place = S(r, "city"); if (place == "") place = S(r, "locality");
                            region = (S(r, "principalSubdivision") + ", " + S(r, "countryCode")).Trim(' ', ',');
                        }
                        catch { }
                        SetLocation(lat, lon, place, region, "device location");
                        return true;
                    }
                }
            }
            catch { }
            // 2. approximate location of the internet connection
            try
            {
                var j = Json(Get("https://ipwho.is/?fields=success,city,region,country_code,latitude,longitude"));
                object ok;
                if (j.TryGetValue("success", out ok) && ok is bool && (bool)ok)
                {
                    SetLocation(D(j["latitude"]), D(j["longitude"]), S(j, "city"), (S(j, "region") + ", " + S(j, "country_code")).Trim(' ', ','),
                                "IP location (approximate)");
                    return true;
                }
                SetError("IP geolocation failed");
            }
            catch (Exception ex) { SetError("location unavailable: " + ex.Message); }
            return false;
        }

        void SetLocation(double lat, double lon, string place, string region, string source)
        {
            _lat = lat; _lon = lon; _place = string.IsNullOrEmpty(place) ? null : place; _region = region; _locSource = source;
            _weatherAt = DateTime.MinValue;   // new place: refresh the weather now
        }

        bool FetchWeather()
        {
            try
            {
                var j = Json(Get("https://api.open-meteo.com/v1/forecast?latitude=" + Coord(_lat.Value) + "&longitude=" + Coord(_lon.Value) +
                                 "&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,is_day&timezone=auto"));
                var c = (Dictionary<string, object>)j["current"];
                var info = new WeatherInfo
                {
                    TempC = D(c["temperature_2m"]), Humidity = D(c["relative_humidity_2m"]), FeelsLikeC = D(c["apparent_temperature"]),
                    Code = Convert.ToInt32(c["weather_code"], CultureInfo.InvariantCulture), IsDay = Convert.ToInt32(c["is_day"], CultureInfo.InvariantCulture) == 1,
                    Place = _place, Region = _region, LocationSource = _locSource, Updated = DateTime.Now
                };
                lock (_lock) if (_enabled) _latest = info;   // switched off meanwhile: drop it
                return true;
            }
            catch (Exception ex) { SetError("weather unavailable: " + ex.Message); return false; }
        }

        void SetError(string msg)
        {
            lock (_lock)
            {
                if (_latest == null && _enabled) _latest = new WeatherInfo { Error = msg };
                else _latest.Error = msg;   // keep showing the last good reading
            }
        }

        /// WMO weather code -> (symbol, description)
        public static string[] Describe(int code, bool day)
        {
            if (code == 0) return new[] { day ? "☀" : "☾", "Clear" };
            if (code == 1) return new[] { day ? "☀" : "☾", "Mainly clear" };
            if (code == 2) return new[] { "⛅", "Partly cloudy" };
            if (code == 3) return new[] { "☁", "Overcast" };
            if (code == 45 || code == 48) return new[] { "≈", "Fog" };
            if (code >= 51 && code <= 57) return new[] { "☂", "Drizzle" };
            if (code >= 61 && code <= 67) return new[] { "☂", "Rain" };
            if (code >= 71 && code <= 77) return new[] { "❄", "Snow" };
            if (code >= 80 && code <= 82) return new[] { "☂", "Rain showers" };
            if (code == 85 || code == 86) return new[] { "❄", "Snow showers" };
            if (code >= 95) return new[] { "⚡", "Thunderstorm" };
            return new[] { "☁", "Cloudy" };
        }

        public void Dispose() { _timer.Dispose(); }
    }
}
