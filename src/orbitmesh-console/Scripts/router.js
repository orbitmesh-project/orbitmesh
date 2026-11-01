import { store } from "./store.js";
import Login from "../Pages/Login.js";
import Home from "../Pages/Home.js";
import ConsoleLog from "../Pages/ConsoleLog.js";
import Edges from "../Pages/Edges.js";
import Packages from "../Pages/Packages.js";
import Variables from "../Pages/Variables.js";
import PackageRepository from "../Pages/PackageRepository.js";
import TelemetryItems from "../Pages/TelemetryItems.js";
import MessageHandlers from "../Pages/MessageHandlers.js";
import Credentials from "../Pages/Credentials.js";
import SingleSignOn from "../Pages/SingleSignOn.js";
import ConfigurationEditor from "../Pages/ConfigurationEditor.js";
import ScheduledTasks from "../Pages/ScheduledTasks.js";

const { createRouter, createWebHistory } = VueRouter;

const routes = [
    { path: "/login", component: Login },
    // The Server sends the browser back here after signing in; app.js has already handled it (and moved on) before the router starts.
    { path: "/signin-callback", redirect: () => ({ path: "/", query: {} }) },
    { path: "/", component: Home },
    { path: "/console", component: ConsoleLog },
    { path: "/edges", component: Edges },
    { path: "/packages", component: Packages },
    { path: "/variables", component: Variables },
    { path: "/repository", component: PackageRepository },
    { path: "/telemetry", component: TelemetryItems },
    { path: "/messages", component: MessageHandlers },
    { path: "/credentials", component: Credentials },
    { path: "/sso", component: SingleSignOn },
    { path: "/configuration", component: ConfigurationEditor },
    { path: "/scheduledtasks", component: ScheduledTasks }
];

export const router = createRouter({
    // History-mode routing (not hash) - Program.cs's IsSpa fallback serves index.html for any
    // unmatched sub-path under this base, so /console-next/packages works on a hard reload too.
    history: createWebHistory("/console-next/"),
    routes
});

router.beforeEach((to) => {
    if (to.path !== "/login" && !store.isLoggedIn) {
        // Remember where the person was going: the sign-in brings them back to it.
        return to.fullPath === "/" ? "/login" : { path: "/login", query: { next: to.fullPath } };
    }
    if (to.path === "/login" && store.isLoggedIn) {
        return "/";
    }
    return true;
});
