using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

// Cargas XML → Cuentas (schema 45): a saved mail account is Gmail or Hotmail/Outlook.
// Gmail signs in with its 16-character app password, as before. Microsoft no longer accepts passwords from other
// programs (IMAP and SMTP need OAuth2), so a Hotmail account is connected once with a code: the screen shows the
// code, the user types it at microsoft.com/link and signs in there, and the server keeps only the refresh token
// (protected, in the same column as the Gmail password). Every read or send asks Microsoft for a short access
// token with it. Microsoft needs the ID of an application registered once in Azure (Entra) by the technician;
// it is saved in POS365_MailMicrosoftApp and is not a secret.
internal static class MailLogin
{
    internal const string Gmail="gmail",Outlook="outlook";
    internal static string Name(string provider)=>provider==Outlook?"Hotmail":"Gmail";
    internal sealed record MailBox(Guid Id,string Provider,string Email,string Secret);
    // A rejected sign-in that needs the user (wrong password, account disconnected from Microsoft…).
    internal sealed class LoginRejected(string message):AuthenticationException(message);

    const string Authority="https://login.microsoftonline.com/common/oauth2/v2.0/";
    const string Scopes="offline_access https://outlook.office.com/IMAP.AccessAsUser.All https://outlook.office.com/SMTP.Send";
    static readonly HttpClient Http=new(){Timeout=TimeSpan.FromSeconds(30)};
    static readonly ConcurrentDictionary<Guid,(string Token,DateTime Until)> Tokens=new();
    internal static readonly Regex ClientIdFormat=new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");

    internal static string Rejected(string provider)=>provider==Outlook
        ?"Microsoft ya no deja entrar a la cuenta Hotmail. Quítela y vuelva a conectarla en Cargas XML → Cuentas."
        :"Gmail rechazó la contraseña de aplicación. Revise la cuenta en Cargas XML → Cuentas.";

    // The account, with its secret unprotected. Null when it no longer exists; CryptographicException when unreadable.
    internal static async Task<MailBox?> Read(SqlConnection db,IDataProtector protector,Guid id,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT Provider,Email,ProtectedPassword FROM dbo.POS365_MailAccount WHERE AccountId=@id",db);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return null;
        return new(id,rd.GetString(0),rd.GetString(1),protector.Unprotect(rd.GetString(2)));
    }

    internal static async Task<string?> ClientId(SqlConnection db,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT ClientId FROM dbo.POS365_MailMicrosoftApp WHERE Id=1",db);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }
    internal static async Task SaveClientId(SqlConnection db,string clientId,string user,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("""
            IF EXISTS(SELECT 1 FROM dbo.POS365_MailMicrosoftApp WHERE Id=1)
             UPDATE dbo.POS365_MailMicrosoftApp SET ClientId=@c,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@u WHERE Id=1 AND ClientId<>@c;
            ELSE INSERT dbo.POS365_MailMicrosoftApp(Id,ClientId,UpdatedBy) VALUES(1,@c,@u);
            """,db);
        cmd.Parameters.Add("@c",SqlDbType.VarChar,36).Value=clientId.ToLowerInvariant();
        cmd.Parameters.Add("@u",SqlDbType.NVarChar,256).Value=user;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal sealed record TokenAnswer(string? Access,string? Refresh,int ExpiresIn,string? Error);
    internal static async Task<TokenAnswer> Token(string endpoint,Dictionary<string,string> form,CancellationToken ct)
    {
        using var response=await Http.PostAsync(Authority+endpoint,new FormUrlEncodedContent(form),ct);
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var r=json.RootElement;
        string? S(string name)=>r.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        int expires=r.TryGetProperty("expires_in",out var e)&&e.ValueKind==JsonValueKind.Number?e.GetInt32():3600;
        return new(S("access_token"),S("refresh_token"),expires,S("error"));
    }

    // What goes to IMAP/SMTP: the Gmail app password, or a fresh Microsoft access token. Microsoft may hand back a
    // new refresh token; it replaces the saved one.
    static async Task<string> Access(SqlConnection db,IDataProtector protector,MailBox box,CancellationToken ct)
    {
        if(box.Provider!=Outlook)return box.Secret;
        if(Tokens.TryGetValue(box.Id,out var cached)&&cached.Until>DateTime.UtcNow)return cached.Token;
        var clientId=await ClientId(db,ct)??throw new LoginRejected("Falta el ID de aplicación de Microsoft. Vuelva a conectar la cuenta Hotmail en Cargas XML → Cuentas.");
        var answer=await Token("token",new(){["grant_type"]="refresh_token",["client_id"]=clientId,["refresh_token"]=box.Secret,["scope"]=Scopes},ct);
        if(answer.Access is null)
        {
            if(answer.Error is "invalid_grant" or "invalid_client" or "unauthorized_client" or "interaction_required")throw new LoginRejected(Rejected(Outlook));
            throw new HttpRequestException("Microsoft no entregó el permiso: "+(answer.Error??"sin respuesta"));
        }
        if(answer.Refresh is {Length:>0} refresh&&refresh!=box.Secret)
        {
            await using var save=new SqlCommand("UPDATE dbo.POS365_MailAccount SET ProtectedPassword=@p WHERE AccountId=@id AND Provider='outlook'",db);
            save.Parameters.Add("@p",SqlDbType.NVarChar,-1).Value=protector.Protect(refresh);
            save.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=box.Id;
            await save.ExecuteNonQueryAsync(ct);
        }
        Remember(box.Id,answer.Access,answer.ExpiresIn);
        return answer.Access;
    }
    internal static void Remember(Guid id,string token,int expiresIn)=>Tokens[id]=(token,DateTime.UtcNow.AddSeconds(Math.Max(60,expiresIn-300)));
    internal static void Forget(Guid id)=>Tokens.TryRemove(id,out _);

    internal static async Task ConnectImap(ImapClient client,string provider,string email,string secret,CancellationToken ct)
    {
        await client.ConnectAsync(provider==Outlook?"outlook.office365.com":"imap.gmail.com",993,SecureSocketOptions.SslOnConnect,ct);
        if(provider==Outlook)await client.AuthenticateAsync(new SaslMechanismOAuth2(email,secret),ct);
        else await client.AuthenticateAsync(email,secret,ct);
    }
    internal static async Task Imap(ImapClient client,SqlConnection db,IDataProtector protector,MailBox box,CancellationToken ct)
    {
        var secret=await Access(db,protector,box,ct);
        try{await ConnectImap(client,box.Provider,box.Email,secret,ct);}
        catch(AuthenticationException ex) when(ex is not LoginRejected){Forget(box.Id);throw new LoginRejected(Rejected(box.Provider));}
    }
    // Connects and signs in; nothing is sent yet.
    internal static async Task Smtp(SmtpClient client,SqlConnection db,IDataProtector protector,MailBox box,CancellationToken ct)
    {
        var secret=await Access(db,protector,box,ct);
        if(box.Provider==Outlook)
        {
            await client.ConnectAsync("smtp-mail.outlook.com",587,SecureSocketOptions.StartTls,ct);
            try{await client.AuthenticateAsync(new SaslMechanismOAuth2(box.Email,secret),ct);}
            catch(AuthenticationException ex) when(ex is not LoginRejected){Forget(box.Id);throw new LoginRejected(Rejected(box.Provider));}
        }
        else
        {
            await client.ConnectAsync("smtp.gmail.com",465,SecureSocketOptions.SslOnConnect,ct);
            try{await client.AuthenticateAsync(box.Email,secret,ct);}
            catch(AuthenticationException ex) when(ex is not LoginRejected){throw new LoginRejected(Rejected(box.Provider));}
        }
    }

    // Every folder with received mail. Gmail: "Todos" (each mail of every label once) and Spam. Others (Hotmail…):
    // the inbox and every other folder, Spam included. Sent, Drafts and Trash are left out: no received invoices there.
    internal static async Task<List<IMailFolder>> Folders(ImapClient client,CancellationToken ct)
    {
        var special=(client.Capabilities&(ImapCapabilities.SpecialUse|ImapCapabilities.XList))!=0;
        IMailFolder? Special(SpecialFolder kind)
        {
            if(!special)return null;
            try{return client.GetFolder(kind);}
            catch(Exception ex) when(ex is NotSupportedException or FolderNotFoundException){return null;}
        }
        var list=new List<IMailFolder>();
        if(Special(SpecialFolder.All) is { } all)
        {
            list.Add(all);
            if(Special(SpecialFolder.Junk) is { } junk)list.Add(junk);
            return list;
        }
        list.Add(client.Inbox);
        if(client.PersonalNamespaces.Count>0)
            foreach(var f in await client.GetFoldersAsync(client.PersonalNamespaces[0],StatusItems.None,false,ct))
            {
                if(f.FullName==client.Inbox.FullName||(f.Attributes&(FolderAttributes.Inbox|FolderAttributes.NoSelect|FolderAttributes.NonExistent|FolderAttributes.Sent|FolderAttributes.Drafts|FolderAttributes.Trash))!=0)continue;
                list.Add(f);
            }
        return list.Take(60).ToList();
    }

    // ---- Connecting a Hotmail account with a code (OAuth 2.0 device authorization). ----
    internal sealed record Pending(string Email,string Receiver,string ClientId,string DeviceCode,DateTime Until,int Interval,DateTime Next);
    internal static readonly ConcurrentDictionary<Guid,Pending> Waiting=new();
    internal sealed record Started(Guid Id,string UserCode,string Url,int Interval,int ExpiresIn);

    internal static async Task<Started> Start(string email,string receiver,string clientId,CancellationToken ct)
    {
        foreach(var (key,old) in Waiting)if(old.Until<DateTime.UtcNow)Waiting.TryRemove(key,out _);
        if(Waiting.Count>20)throw new InvalidOperationException("Hay demasiadas conexiones pendientes. Espere unos minutos.");
        using var response=await Http.PostAsync(Authority+"devicecode",new FormUrlEncodedContent(new Dictionary<string,string>{["client_id"]=clientId,["scope"]=Scopes}),ct);
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var r=json.RootElement;
        string S(string name)=>r.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        int N(string name,int fallback)=>r.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetInt32():fallback;
        if(S("device_code").Length==0)
            throw new InvalidOperationException(S("error") is "invalid_client" or "unauthorized_client" or "invalid_request"
                ?"Microsoft no acepta ese ID de aplicación. Revíselo con el técnico (debe permitir cuentas personales y flujos de cliente público)."
                :"Microsoft no respondió. Intente de nuevo en un momento.");
        var id=Guid.NewGuid();var interval=Math.Clamp(N("interval",5),2,30);var expires=Math.Clamp(N("expires_in",900),60,1800);
        Waiting[id]=new(email,receiver,clientId,S("device_code"),DateTime.UtcNow.AddSeconds(expires),interval,DateTime.UtcNow);
        var url=S("verification_uri");if(!url.StartsWith("https://",StringComparison.Ordinal))url="https://microsoft.com/link";
        return new(id,S("user_code"),url,interval,expires);
    }
}
