// The few things the docs need from the browser: the theme, copy buttons, and the search shortcuts (/ and Ctrl+K or ⌘K).
// Event handlers are on the document, so they work for whatever Blazor renders.
(function () {
    var root = document.documentElement;

    function isDark() {
        var chosen = root.getAttribute("data-theme");
        if (chosen) return chosen === "dark";
        return window.matchMedia("(prefers-color-scheme: dark)").matches;
    }

    window.novisDocs = {
        toggleTheme: function () {
            var next = isDark() ? "light" : "dark";
            root.setAttribute("data-theme", next);
            try { localStorage.setItem("novis-docs-theme", next); } catch (e) { }
        }
    };

    document.addEventListener("click", function (event) {
        var toggle = event.target.closest("[data-theme-toggle]");
        if (toggle) {
            window.novisDocs.toggleTheme();
            return;
        }

        var copy = event.target.closest(".code .copy");
        if (copy) {
            var code = copy.closest(".code").querySelector("pre").innerText.replace(/\n$/, "");
            var written = navigator.clipboard && navigator.clipboard.writeText
                ? navigator.clipboard.writeText(code)
                : Promise.reject(new Error("No clipboard API"));
            written.catch(function () {
                // Older browsers, or a page without clipboard permission: copy through a selection.
                var area = document.createElement("textarea");
                area.value = code;
                area.setAttribute("readonly", "");
                area.style.position = "fixed";
                area.style.opacity = "0";
                document.body.appendChild(area);
                area.select();
                var ok = document.execCommand("copy");
                document.body.removeChild(area);
                if (!ok) throw new Error("Copy failed");
            }).then(function () {
                show("Copied", true);
            }, function () {
                show("Couldn't copy", false);
            });
        }

        function show(text, ok) {
            copy.textContent = text;
            copy.classList.toggle("done", ok);
            setTimeout(function () { copy.textContent = "Copy"; copy.classList.remove("done"); }, 1600);
        }
    });

    document.addEventListener("keydown", function (event) {
        var slash = event.key === "/" && !event.ctrlKey && !event.metaKey && !event.altKey;
        var commandK = (event.key === "k" || event.key === "K") && (event.ctrlKey || event.metaKey);
        if (!slash && !commandK) return;
        if (slash && event.target.closest("input, textarea, select, [contenteditable]")) return;
        var search = document.getElementById("site-search");
        if (search) {
            event.preventDefault();
            search.focus();
        }
    });
})();
