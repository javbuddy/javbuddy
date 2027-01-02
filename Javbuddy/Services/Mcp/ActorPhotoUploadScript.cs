using System.Text.RegularExpressions;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Mcp;

/// <summary>The bash script with which a user uploads a folder of their own pictures to an actor's gallery, through
/// <c>POST /api/v1/actors/{id}/photos</c>. The one template behind the MCP prompt (<see cref="McpActorPhotoPrompts"/>)
/// and docs/configuration.md, which ContractSnapshotTests compares with it. The server fills in its address and the upload
/// route's own limits. The actor, album and folder stay placeholders: no text a caller sent ends up in the script.</summary>
public static partial class ActorPhotoUploadScript
{
    public const string ActorPlaceholder = "ACTOR_ID";
    public const string AlbumPlaceholder = "ALBUM_ID";
    public const string FolderPlaceholder = "FOLDER";

    /// <summary>The variable of the user's shell the script reads Api__Key from.</summary>
    public const string KeyVariable = "JAVBUDDY_API_KEY";

    /// <summary>Javbuddy's address as the request reached it (<see cref="RequestBaseUrl"/>), or null when it has anything but
    /// a plain host name or address and a port: the Host header is outside input, and a valid one can hold <c>$(...)</c> or
    /// an apostrophe.</summary>
    public static string? SafeAddress(HttpRequest request)
    {
        try
        {
            return RequestBaseUrl.From(request) is var address && PlainAddress().IsMatch(address) ? address : null;
        }
        catch (ArgumentException)
        {
            // An international name that can't be written as punycode.
            return null;
        }
    }

    [GeneratedRegex(@"\Ahttps?://[A-Za-z0-9._:\[\]-]+\z")]
    private static partial Regex PlainAddress();

    /// <summary>The script, without a line break at its end.</summary>
    /// <param name="address">Javbuddy's scheme and host, from <see cref="SafeAddress"/>.</param>
    // Kept to what the bash 3.2 and the BSD tools of macOS have: no ${x,,}, mapfile or stat, and no "set -u", which takes an
    // empty array for an unset one there. The requests take the files in the shell's order, "10" before "2"; only within a
    // request does the server put "2" first.
    public static string Render(string address, ImageUploadSettings settings) =>
        $$"""
        #!/usr/bin/env bash
        # Uploads the images and clips of a folder to an actor's gallery. First put Api__Key in this variable of your
        # terminal: read -rs {{KeyVariable}} && export {{KeyVariable}}
        actor='{{ActorPlaceholder}}'
        album='{{AlbumPlaceholder}}' # empty for no album
        folder='{{FolderPlaceholder}}'

        url='{{address}}'
        max_files={{settings.MaxBatchFiles}} # files in a request, from ImageUpload__MaxBatchFiles
        max_image={{settings.MaxSizeBytes}} # bytes of an image, from ImageUpload__MaxSizeMb
        max_request={{ApiActorPhotoOperations.PhotosRequestLimit(settings)}} # bytes of a whole request

        stop() { printf '%s\n' "$@" >&2; exit 1; }

        [ -n "${{KeyVariable}}" ] || stop '{{KeyVariable}} is not set, or not exported.'
        case $actor in '' | *[!0-9]*) stop "actor must be the actor's id." ;; esac
        case $album in *[!0-9]*) stop "album must be the album's id, or empty." ;; esac
        [ -d "$folder" ] || stop "There is no folder $folder"

        shopt -s nullglob nocasematch
        files=() sizes=() left_out=()
        for file in "$folder"/*; do
          case $file in
            *.jpg | *.jpeg | *.png | *.webp | *.gif) max=$max_image ;;
            *.mp4 | *.webm) max=$((max_request - 2048)) ;;
            *) continue ;;
          esac
          [ -f "$file" ] || continue
          size=0
          [ ! -r "$file" ] || size=$(($(wc -c < "$file")))
          if [ "$size" -gt 0 ] && [ "$size" -le "$max" ]; then
            files+=("$file") sizes+=("$size")
          else
            left_out+=("$file")
          fi
        done
        if [ ${#left_out[@]} -gt 0 ]; then
          printf 'Left out, because it is empty, unreadable or too large: %s\n' "${left_out[@]}" >&2
        fi
        total=${#files[@]}
        [ "$total" -gt 0 ] || stop 'There is nothing to upload.'

        # Each request takes as many files as fit, counting 1 KB for what the form adds to each.
        sent=0 request=0
        while [ "$sent" -lt "$total" ]; do
          request=$((request + 1)) next=$sent bytes=1024 form=()
          [ -z "$album" ] || form+=(-F "albumId=$album")
          while [ "$next" -lt "$total" ] && [ $((next - sent)) -lt "$max_files" ] &&
            [ $((bytes + sizes[next] + 1024)) -le "$max_request" ]; do
            path=${files[next]}
            path=${path//\\/\\\\}
            path=${path//\"/\\\"}
            form+=(-F "files=@\"$path\"")
            bytes=$((bytes + sizes[next] + 1024)) next=$((next + 1))
          done
          echo "Request $request: files $((sent + 1)) to $next of $total"
          answer=$(curl -sS --fail-with-body -w '\nHTTP status %{http_code}' -H "X-Api-Key: ${{KeyVariable}}" \
            "${form[@]}" "$url/api/v1/actors/$actor/photos") && [[ $answer == *' 201' ]] || {
            printf '%s\n' "$answer" >&2
            [ "$sent" -eq 0 ] || printf '%s\n' "Uploaded before it: $sent files, up to ${files[sent - 1]}" \
              'Move those out of the folder before you run this again.' >&2
            stop "Request $request failed. Its files go from ${files[sent]}" "to ${files[next - 1]}" 'Nothing after them was sent.'
          }
          sent=$next
        done
        echo "Uploaded $sent files, left out ${#left_out[@]}."
        """.ReplaceLineEndings("\n"); // Whatever this file was checked out with.
}
