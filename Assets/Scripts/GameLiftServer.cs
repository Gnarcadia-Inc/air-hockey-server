using UnityEngine;
using System.Net.Sockets;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using Aws.GameLift.Server;
using Aws.GameLift.Server.Model;
using UnityEngine.Networking;
using System;
using System.Collections;
using UnityEngine;
using Aws.GameLift.Server;
using Aws.GameLift.Server.Model;
using Fleck; // WebSocket library
using System.Linq;
using Newtonsoft.Json;
//using Internal;

public class GameLiftServer : MonoBehaviour
{
    private Dictionary<IWebSocketConnection, PlayerInfo> connectedPlayers = new Dictionary<IWebSocketConnection, PlayerInfo>();
    private Dictionary<IWebSocketConnection, PlayerInfo> disconnectedPlayers = new Dictionary<IWebSocketConnection, PlayerInfo>();
    private bool allPlayersReady = false;
    private WebSocketServer webSocketServer;

    private Game currentGame;
    private GameSession currentGameSession;
    private bool newGameFlag = true;

    private bool endFlag = false;

    private string winnerId;
    private string homeId;

    private bool playerTeamSwitcher = false;
    private int playerEndCount = 0;

    private int pendingOperations = 0;
    private bool allWagersResolved = false;

    private int rematchCount = 0;
    private int rematchAcceptCount = 0;
    private int rematchDeclineCount = 0;

    private Coroutine rematchDelayCoroutine;

    private bool onProcessTerminating = false;

    private const string userApiEndpoint = "https://yourapi.example.com/api/games/user"; // Replace with your actual API URL for user token auth

    private string lobbyDataUrl = "https://script.google.com/macros/s/AKfycbyXd-QQ30npV3XXbPcXTc_ljWwUeMo-hJYvocplgeZnVjLgMfpDDqD7pQT6st1ssxJD/exec";

    private string baseUrl = "https://5se3a45vc1.execute-api.us-west-2.amazonaws.com/relay";

    void Awake()
    {
        // Ensure the GameObject is not destroyed when loading a new scene
        DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        var outcome = GameLiftServerAPI.InitSDK();

        if (outcome.Success)
        {
            Log("GameLift initialized successfully.");

            //Server Logging
            string logPath = "/local/game/server_log.txt";
            if (!Directory.Exists("/local/game"))
                Directory.CreateDirectory("/local/game");

            if (!File.Exists(logPath))
                File.WriteAllText(logPath, $"--- Server Log Started {DateTime.UtcNow} ---\n");

            ProcessReady();
        }
        else
        {
            Log("GameLift initialization failed.");
            Application.Quit();
        }


        //MAKE FUNCTION THAT SENDS OUT THE UPDATE MESSAGE ANY TIME THE GAMES START TIME IS CHANGED (DELAYS OR PAUSES)

        StartWebSocketServer();
    }

    private void ProcessReady()
    {
        int gamePort = ServerConfig.Port;
        Log($"Starting GameLift process on port {gamePort}");

        var processParameters = new ProcessParameters(
            OnGameSession,
            OnUpdateGameSession,
            OnProcessTerminate,
            OnHealthCheck,
            gamePort,
            new LogParameters(new List<string> { "/local/game/server_log.txt" })
        );

        var outcome = GameLiftServerAPI.ProcessReady(processParameters);
        if (outcome.Success)
        {
            Log("GameLift process is ready.");
        }
        else
        {
            Log($"GameLift process initialization failed: {outcome.Error}");
        }
    }


    private void OnGameSession(GameSession gameSession)
    {
        //var updateGameSessionRequest = new UpdateGameSessionRequest
        //{
        //    MaximumPlayerSessionCount = 12 // Set this to match the max players in your rule set
        //};
        //var updateResponse = await GameLiftServerAPI.UpdateGameSession(updateGameSessionRequest);

        //if (updateResponse.Success)
        //{
        //    newGameFlag = true;

        //    UnityEngine.Debug.Log($"Game session activated: {gameSession.GameSessionId}");
        //    GameLiftServerAPI.ActivateGameSession();
        //}
        //else
        //{
        //    UnityEngine.Debug.LogError($"Update response failed");
        //}

        Log($"Game session activated: {gameSession.GameSessionId}");

        currentGameSession = gameSession;

        // Reset game data
        currentGame = null;
        newGameFlag = true;
        playerEndCount = 0;
        allPlayersReady = false;
        onProcessTerminating = false;

        connectedPlayers.Clear();
        disconnectedPlayers.Clear();

        GameLiftServerAPI.ActivateGameSession();
    }

    void OnUpdateGameSession(UpdateGameSession updateGameSession)
    {
        // Handle any game session attribute changes here (if applicable)
    }

    private void OnProcessTerminate()
    {
        onProcessTerminating = true;

        List<WagerResult> wagersToResolve = new List<WagerResult>();

        // Track operations to ensure coroutine completion
        pendingOperations = 0;

        foreach (var client in disconnectedPlayers.Keys)
        {
            float amountWon = 0f;
            int status = 0;

            if (disconnectedPlayers[client].PlayerId == winnerId)
            {
                status = 1; // winner

                int profit = (int)((float)Mathf.Abs(currentGame.gameWager));
                amountWon = Mathf.Abs(currentGame.gameWager) + profit;
            }

            wagersToResolve.Add(new WagerResult
            {
                sessionId = disconnectedPlayers[client].PlayerSessionId,
                status = status,
                winAmount = amountWon
            });

            pendingOperations++;
        }


        foreach (var client in connectedPlayers.Keys)
        {
            float amountWon = 0f;
            int status = 0;

            if (connectedPlayers[client].PlayerId == winnerId)
            {
                status = 1; // winner

                int profit = (int)((float)Mathf.Abs(currentGame.gameWager));
                amountWon = Mathf.Abs(currentGame.gameWager) + profit;
            }

            wagersToResolve.Add(new WagerResult
            {
                sessionId = connectedPlayers[client].PlayerSessionId,
                status = status,
                winAmount = amountWon
            });

            pendingOperations++;
        }

        // Send all wagers in one request
        StartCoroutine(ResolveAllWagers(wagersToResolve));
    }

    private IEnumerator ResolveAllWagers(List<WagerResult> wagers)
    {
        if (wagers.Count == 0)
        {
            yield break;
        }

        string url = $"{baseUrl}/wager/resolve";
        string jsonPayload = JsonConvert.SerializeObject(wagers);

        UnityWebRequest request = new UnityWebRequest(url, "POST");
        byte[] bodyRaw = System.Text.Encoding.UTF8.GetBytes(jsonPayload);
        request.uploadHandler = new UploadHandlerRaw(bodyRaw);
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Log("Failed to resolve wagers: " + request.error);
        }
        else
        {
            Log("Wagers resolved: " + request.downloadHandler.text);
        }

        // End sessions for all players
        foreach (var wager in wagers)
        {
            StartCoroutine(EndSession(wager.sessionId));
        }
    }


    public IEnumerator EndSession(int sessionId)
    {
        string url = $"{baseUrl}/session/end";

        string jsonPayload = $"{{\"sessionId\": {sessionId}}}";

        UnityWebRequest request = new UnityWebRequest(url, "POST");
        byte[] bodyRaw = System.Text.Encoding.UTF8.GetBytes(jsonPayload);
        request.uploadHandler = new UploadHandlerRaw(bodyRaw);
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Log("Failed to end session: " + request.error);
        }
        else
        {
            Log("Session ended.");

            OnWagerResolved();
        }
    }

    private IEnumerator PollForOperationsCompletion()
    {
        while (pendingOperations > 0)
        {
            yield return null; // Wait until the next frame
        }

        FinishShutdown();
    }

    private void FinishShutdown()
    {
        foreach (var client in connectedPlayers.Keys)
        {
            client.Send("SERVER_SHUTDOWN");
        }


        // Allow time for cleanup before termination
        Task.Run(async () =>
        {
            await Task.Delay(5000); // Wait 5 seconds for clients to handle the shutdown
            GameLiftServerAPI.ProcessEnding();
            Application.Quit();
        });
    }

    public void OnWagerResolved()
    {
        pendingOperations--;

        if (pendingOperations == 0)
        {
            FinishShutdown();
        }
    }

    private bool OnHealthCheck()
    {
        Log("Performing health check.");
        return true;
    }

    private void StartWebSocketServer()
    {
        int port = ServerConfig.Port;

        webSocketServer = new WebSocketServer($"ws://0.0.0.0:{port}");
        webSocketServer.Start(socket =>
        {
            socket.OnOpen = () =>
            {
                Log($"Client connected: {socket.ConnectionInfo.ClientIpAddress}");
            };

            socket.OnMessage = message =>
            {
                HandleClientMessage(socket, message);
            };

            socket.OnClose = () =>
            {
                Log($"Client disconnected: {socket.ConnectionInfo.ClientIpAddress}");

                if (connectedPlayers.ContainsKey(socket))
                {
                    string tempId = connectedPlayers[socket].PlayerId;

                    disconnectedPlayers[socket] = connectedPlayers[socket];
                    TimeSpan difference = DateTime.UtcNow - currentGame.startTime;
                    disconnectedPlayers[socket].minutesPlayed = (int)Math.Round(difference.TotalMinutes);

                    connectedPlayers.Remove(socket);

                    if (disconnectedPlayers.Count >= 1)//CAN CHANGE THIS TO MORE SPECIFIC CONDITIONS
                    {
                        if (!onProcessTerminating)
                        {
                            winnerId = connectedPlayers.First().Value.PlayerId;
                            OnProcessTerminate();
                        }
                    }
                    else
                    {
                        foreach (var client in connectedPlayers.Keys)
                        {
                            client.Send($"PLAYER_LEFT {tempId}");
                        }
                    }
                }
            };

            socket.OnError = error =>
            {
                Log($"WebSocket error: {error.Message}");
            };
        });

        Log($"WebSocket server started on ws://0.0.0.0:{port}");
    }

    private void HandleClientMessage(IWebSocketConnection socket, string message)
    {
        var parts = message.Split(' ');

        if (parts[0] == "AUTH")
        {
            string playerId = parts[1];
            string playerUsername = parts[2];
            int playerGnight = int.Parse(parts[3]);
            int gameWager = int.Parse(parts[4]);
            int gameOdds = int.Parse(parts[5]);
            int playerSessionId = int.Parse(parts[6]);
            int gameDuration = int.Parse(parts[7]);

            if (newGameFlag)
            {
                currentGame = new Game();
                currentGame.startTime = DateTime.UtcNow;
                currentGame.gameDuration = gameDuration;
                currentGame.gameWager = gameWager;
                currentGame.gameOdds = gameOdds;

                currentGame.endTime = currentGame.startTime.AddSeconds(gameDuration);

                newGameFlag = false;
                endFlag = false;
            }

            currentGame.score[playerId] = 0;

            connectedPlayers[socket] = new PlayerInfo
            {
                PlayerId = playerId,
                PlayerUsername = playerUsername,
                PlayerGnight = playerGnight,
                PlayerSessionId = playerSessionId
            };


            socket.Send("AUTH_SUCCESS");

            Log("Player session validated.");

            if (connectedPlayers.Count >= 2)
            {
                string[] colors = { "pink", "green" };
                int colorCounter = 0;

                foreach (var client in connectedPlayers.Keys)
                {
                    var opponent = (IWebSocketConnection)null;

                    foreach (var opponentClient in connectedPlayers.Keys)
                    {
                        if (opponentClient != client)
                        {
                            opponent = opponentClient;
                        }

                    }

                    bool homeFlag = (colorCounter == 0) ? true : false;


                    string startTimeString = currentGame.startTime.ToString("o");

                    //SEND OPPONENTS NAME (AND COLOUR) TO EACH CLIENT
                    string gameStartMessage = $"GAME_START {connectedPlayers[opponent].PlayerId} {connectedPlayers[opponent].PlayerUsername} {connectedPlayers[opponent].PlayerGnight} {colors[colorCounter]} {homeFlag} {startTimeString} {currentGame.gameDuration}";

                    colorCounter++;

                    client.Send(gameStartMessage);
                }
            }
        }
        else if (parts[0] == "STOPPER_UPDATE")
        {
            string playerId = parts[1];
            float posX = float.Parse(parts[2]);
            float posZ = float.Parse(parts[3]);
            float veloX = float.Parse(parts[4]);
            float veloZ = float.Parse(parts[5]);

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    string stateUpdateMessage = $"STOPPER_UPDATE {posX} {posZ} {veloX} {veloZ}";

                    client.Send(stateUpdateMessage);
                }
            }
        }
        else if (parts[0] == "PUCK_UPDATE")
        {
            string playerId = parts[1];
            float posX = float.Parse(parts[2]);
            float posZ = float.Parse(parts[3]);
            float veloX = float.Parse(parts[4]);
            float veloZ = float.Parse(parts[5]);

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    string stateUpdateMessage = $"PUCK_UPDATE {posX} {posZ} {veloX} {veloZ}";

                    client.Send(stateUpdateMessage);
                }
            }
        }
        else if (parts[0] == "PUCK_HIT")
        {
            string playerId = parts[1];
            float veloX = float.Parse(parts[2]);
            float veloZ = float.Parse(parts[3]);

            Log("FUCK HIT");

            Log("N PUCK HIT");

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    Log("CRO 1a");

                    string stateUpdateMessage = $"PUCK_HIT {veloX} {veloZ}";

                    client.Send(stateUpdateMessage);

                    Log("CRO 1b");
                }
            }
        }
        else if (parts[0] == "PUCK_SWITCH")
        {
            string playerId = parts[1];
            float posX = float.Parse(parts[2]);
            float posZ = float.Parse(parts[3]);
            float veloX = float.Parse(parts[4]);
            float veloZ = float.Parse(parts[5]);

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    string stateUpdateMessage = $"PUCK_SWITCH {posX} {posZ}" +
                        $" {veloX} {veloZ}";

                    client.Send(stateUpdateMessage);
                }
            }
        }
        else if (parts[0] == "ADD_GOAL")
        {
            string scorerId = parts[1];

            if (currentGame == null) return;

            if (!currentGame.score.ContainsKey(scorerId))
                currentGame.score[scorerId] = 0;

            currentGame.score[scorerId] += 1;

            // Identify the two player ids in the match
            var playerIds = connectedPlayers.Values.Select(p => p.PlayerId).Distinct().ToList();
            if (playerIds.Count < 2) return; // not enough players yet

            string p1 = playerIds[0];
            string p2 = playerIds[1];

            int s1 = currentGame.score.TryGetValue(p1, out var v1) ? v1 : 0;
            int s2 = currentGame.score.TryGetValue(p2, out var v2) ? v2 : 0;

            // WinnerId is whoever is leading (tie => keep previous winnerId or set null)
            if (s1 > s2) winnerId = p1;
            else if (s2 > s1) winnerId = p2;
            // else tie: leave winnerId as-is or set winnerId = null;

            // Send "yourScore opponentScore" to each client
            foreach (var kv in connectedPlayers)
            {
                var client = kv.Key;
                var info = kv.Value;

                int myScore = (info.PlayerId == p1) ? s1 : s2;
                int oppScore = (info.PlayerId == p1) ? s2 : s1;

                client.Send($"ADD_GOAL {myScore} {oppScore}");
            }
        }
        else if (parts[0] == "GAME_END")
        {
            if (!endFlag)
            {
                endFlag = true;

                bool rematchAllowedFlag = (rematchCount > 2) ? false : true;

                foreach (var client in connectedPlayers.Keys)
                {
                    string stateUpdateMessage = $"GAME_END {rematchAllowedFlag}";

                    client.Send(stateUpdateMessage);
                }

                rematchDelayCoroutine = StartCoroutine(RematchDelay());
            }
        }
        else if (parts[0] == "ACCEPT_REMATCH")
        {
            string playerId = parts[1];

            rematchAcceptCount++;

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    string stateUpdateMessage = $"ACCEPT_REMATCH";

                    client.Send(stateUpdateMessage);
                }
            }


            if (rematchAcceptCount >= 2)
            {
                rematchAcceptCount = 0;
                rematchCount++;

                onProcessTerminating = true;

                foreach (var client in connectedPlayers.Keys)
                {
                    string stateUpdateMessage = $"INIT_REMATCH";

                    client.Send(stateUpdateMessage);
                }

                StartCoroutine(RestartGame());
            }
        }
        else if (parts[0] == "DECLINE_REMATCH")
        {
            string playerId = parts[1];

            rematchDeclineCount++;

            foreach (var client in connectedPlayers.Keys)
            {
                if (connectedPlayers[client].PlayerId != playerId)
                {
                    string stateUpdateMessage = $"DECLINE_REMATCH";

                    client.Send(stateUpdateMessage);
                }
            }

            if (rematchDeclineCount >= 2)
            {
                rematchDeclineCount = 0;

                if (!onProcessTerminating)
                {
                    OnProcessTerminate();
                }
            }
        }

        message = null;
    }

    private IEnumerator RestartGame()
    {
        StopCoroutine(rematchDelayCoroutine);
        yield return rematchDelayCoroutine;
        rematchDelayCoroutine = null;

        onProcessTerminating = false;
        endFlag = false;

        //REST OF RESTART LOGIC
    }

    private IEnumerator RematchDelay()
    {
        yield return new WaitForSeconds(10f);


        if (!onProcessTerminating)
        {
            OnProcessTerminate();
        }
    }

    private IEnumerator PostArchiveLobby(string lobbyCode)
    {
        string url = $"{lobbyDataUrl}?action=archive&lobbyCode={lobbyCode}";

        UnityWebRequest request = UnityWebRequest.PostWwwForm(url, "");
        yield return request.SendWebRequest();
    }

    private void Log(string message)
    {
        try
        {
            string timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff");
            File.AppendAllText("/local/game/server_log.txt", $"[{timestamp}] {message}\n");
        }
        catch (Exception e)
        {
            // fallback to Unity console if file writing fails
            Log($"ServerLogger failed: {e}");
        }
    }

    void OnApplicationQuit()
    {
        GameLiftServerAPI.ProcessEnding();
    }

}

public class PlayerInfo
{
    public string PlayerId;
    public string PlayerUsername;
    public int PlayerGnight;
    public int PlayerSessionId;
    public int kills = 0;
    public int deaths = 0;
    public string team;
    public int minutesPlayed = 0;
}

public class ThrownObjectState
{
    public string ID;
    public string Name;
    public UnityEngine.Vector3 Position;
    public UnityEngine.Vector3 Rotation;
    public bool ExplosionFlag;
}

public class Game
{
    public DateTime startTime;
    public string map;
    public int playerLimit;
    public string gameMode;
    public int gameDuration;
    public int gameWager;
    public int gameOdds;
    public DateTime endTime;
    public Dictionary<string, int> score = new Dictionary<string, int>();
    public Dictionary<IWebSocketConnection, PlayerInfo> players = new Dictionary<IWebSocketConnection, PlayerInfo>();
}

[Serializable]
public class WagerResult
{
    public int sessionId;
    public int status;      // 1 = win, 0 = loss
    public float winAmount; // always included, 0 for losses
}

