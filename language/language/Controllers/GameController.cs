using System;
using System.IO;
using System.Text;
using System.Web.Mvc;
using LinguaTide.Engine.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using language.Services;

namespace language.Controllers
{
    public class GameController : Controller
    {
        private static readonly GameAppService App = new GameAppService();

        public ActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public ActionResult StartSites(string seed, string doctrine)
        {
            try
            {
                DoctrineCode code;
                if (!Enum.TryParse(doctrine ?? "TongWen", true, out code))
                    return Error("未知主张");
                return Ok(App.GetStartSites(seed, code));
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult NewWorld()
        {
            try
            {
                JObject body = ReadBody();
                string seed = (string)body["seed"] ?? "demo-1";
                DoctrineCode doctrine;
                if (!Enum.TryParse((string)body["doctrine"] ?? "TongWen", true, out doctrine))
                    return Error("未知主张");
                int? startId = null;
                if (body["startSettlementId"] != null && body["startSettlementId"].Type != JTokenType.Null)
                    startId = (int)body["startSettlementId"];
                bool overwrite = body["overwrite"] != null && (bool)body["overwrite"];
                GameSession session = App.CreateSession(seed, doctrine, startId,
                    (string)body["schoolName"], WorldChallengeCode.Free, (string)body["saveName"], overwrite);
                return Ok(new { sessionId = session.SessionId });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpGet]
        public ActionResult State(string sessionId)
        {
            try
            {
                return Ok(App.BuildState(App.GetSession(sessionId)));
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult Advance()
        {
            try
            {
                JObject body = ReadBody();
                GameSession session = App.GetSession((string)body["sessionId"]);
                int years = (int?)body["years"] ?? 1;
                App.Advance(session, years);
                return Ok(App.BuildState(session));
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult Command()
        {
            try
            {
                JObject body = ReadBody();
                GameSession session = App.GetSession((string)body["sessionId"]);
                JObject payload = body["command"] as JObject;
                if (payload == null) return Error("缺少 command");
                PlayerCommand command = payload.ToObject<PlayerCommand>();
                var results = App.ApplyCommand(session, command);
                return Ok(new { results = results, state = App.BuildState(session) });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpGet]
        public ActionResult Archive(string sessionId)
        {
            try
            {
                return Ok(App.BuildArchive(App.GetSession(sessionId)));
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult Save()
        {
            try
            {
                JObject body = ReadBody();
                GameSession session = App.GetSession((string)body["sessionId"]);
                var snapshot = App.SaveSnapshot(session);
                return Ok(new
                {
                    snapshotId = snapshot.SnapshotId,
                    year = snapshot.Year,
                    state = App.BuildState(session)
                });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult LoadLatest()
        {
            try
            {
                JObject body = ReadBody();
                GameSession current = App.GetSession((string)body["sessionId"]);
                GameSession next = App.LoadLatestAsNewLine(current);
                return Ok(new
                {
                    sessionId = next.SessionId,
                    state = App.BuildState(next)
                });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpGet]
        public ActionResult Worlds()
        {
            try
            {
                return Ok(App.GetSavedWorlds());
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult LoadWorld()
        {
            try
            {
                JObject body = ReadBody();
                GameSession next = App.LoadWorldAsNewLine((string)body["worldId"]);
                return Ok(new
                {
                    sessionId = next.SessionId,
                    state = App.BuildState(next)
                });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult SaveAs()
        {
            try
            {
                JObject body = ReadBody();
                GameSession session = App.GetSession((string)body["sessionId"]);
                bool overwrite = body["overwrite"] != null && (bool)body["overwrite"];
                GameSession next = App.SaveAs(session, (string)body["saveName"], overwrite);
                return Ok(new { sessionId = next.SessionId, state = App.BuildState(next) });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        [HttpPost]
        public ActionResult Exit()
        {
            try
            {
                JObject body = ReadBody();
                bool closed = App.ExitToMenu((string)body["sessionId"]);
                return Ok(new { closed = closed });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        private JObject ReadBody()
        {
            if (Request.InputStream.CanSeek) Request.InputStream.Position = 0;
            using (var reader = new StreamReader(Request.InputStream, Encoding.UTF8))
            {
                string text = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(text)) return new JObject();
                return JObject.Parse(text);
            }
        }

        private ActionResult Ok(object data)
        {
            return Content(JsonConvert.SerializeObject(new { ok = true, data = data }),
                "application/json", Encoding.UTF8);
        }

        private ActionResult Error(string message)
        {
            return Content(JsonConvert.SerializeObject(new { ok = false, error = message }),
                "application/json", Encoding.UTF8);
        }
    }
}
